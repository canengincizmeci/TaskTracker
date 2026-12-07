using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Messaging;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsOutboxPublisherService(
    IServiceScopeFactory scopes,
    RabbitMqOptions rabbit,
    ProductAnalyticsWorkerOptions options,
    ProductAnalyticsMetrics metrics,
    ILogger<ProductAnalyticsOutboxPublisherService> logger) : BackgroundService
{
    private readonly int _batchSize = Math.Clamp(options.BatchSize, 1, 100);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishLoopAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Product analytics outbox publisher session ended ({ErrorType})", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task PublishLoopAsync(CancellationToken ct)
    {
        await using var session = await ProductAnalyticsRabbitSession.OpenAsync(rabbit, options, publisher: true, ct);
        var props = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent
        };

        while (!ct.IsCancellationRequested)
        {
            if (session.Channel.IsClosed)
                throw new IOException("RabbitMQ publisher channel closed.");

            var processedAny = await PublishBatchAsync(session.Channel, props, ct);
            if (!processedAny)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(100, options.PollIntervalMs)), ct);
            }
        }
    }

    public async Task<bool> PublishBatchAsync(IChannel channel, BasicProperties props, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
        var now = DateTime.UtcNow;
        var leaseUntil = now.AddSeconds(Math.Max(10, options.LeaseSeconds));

        List<ProductAnalyticsOutboxMessage> claimed;
        if (db.Database.IsNpgsql())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            claimed = await db.ProductAnalyticsOutboxMessages
                .FromSqlRaw(
                    """
                    SELECT *
                    FROM "ProductAnalyticsOutboxMessages"
                    WHERE "DeliveryStatus" = 'Pending'
                      AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {0})
                      AND ("LockedUntilUtc" IS NULL OR "LockedUntilUtc" <= {0})
                    ORDER BY "Id" ASC
                    LIMIT {1}
                    FOR UPDATE SKIP LOCKED
                    """,
                    now,
                    _batchSize)
                .ToListAsync(ct);

            if (claimed.Count == 0)
            {
                await tx.RollbackAsync(ct);
                return false;
            }

            foreach (var row in claimed)
                row.LockedUntilUtc = leaseUntil;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        else
        {
            claimed = await db.ProductAnalyticsOutboxMessages
                .Where(x => x.DeliveryStatus == ProductAnalyticsOutboxMessage.StatusPending &&
                            (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now) &&
                            (x.LockedUntilUtc == null || x.LockedUntilUtc <= now))
                .OrderBy(x => x.Id)
                .Take(_batchSize)
                .ToListAsync(ct);

            if (claimed.Count == 0)
                return false;

            foreach (var row in claimed)
                row.LockedUntilUtc = leaseUntil;

            await db.SaveChangesAsync(ct);
        }

        foreach (var row in claimed)
        {
            try
            {
                if (row.Stream == TaskTracker.Bussiness.Concrete.ProductAnalyticsTaxonomy.StreamProductAnalytics &&
                    !string.IsNullOrWhiteSpace(row.ActorPseudonym))
                {
                    var withdrawn = await db.ProductAnalyticsOutboxMessages
                        .AsNoTracking()
                        .AnyAsync(x =>
                            x.EventType == "consent_updated" &&
                            x.ActorPseudonym == row.ActorPseudonym &&
                            x.OccurredAtUtc >= row.OccurredAtUtc &&
                            x.PayloadJson.Contains("\"consentGranted\":\"false\""),
                            ct);
                    if (withdrawn)
                    {
                        row.DeliveryStatus = ProductAnalyticsOutboxMessage.StatusDead;
                        row.LockedUntilUtc = null;
                        row.LastError = ProductAnalyticsOutboxMessage.SuppressedReasonConsentWithdrawn;
                        continue;
                    }
                }

                var envelope = new ProductAnalyticsEnvelope(
                    row.EventId,
                    row.Stream,
                    row.EventType,
                    row.SchemaVersion,
                    row.OccurredAtUtc,
                    row.ReceivedAtUtc,
                    row.Source,
                    row.ActorPseudonym,
                    row.SessionPseudonym,
                    row.CorrelationId,
                    row.ConsentPolicyVersion,
                    row.PayloadJson);

                var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope));
                props.MessageId = row.EventId.ToString("D");
                await channel.BasicPublishAsync(
                    options.Exchange,
                    options.RoutingKey,
                    mandatory: true,
                    basicProperties: props,
                    body: body,
                    cancellationToken: ct);

                row.DeliveryStatus = ProductAnalyticsOutboxMessage.StatusPublished;
                row.PublishedAtUtc = DateTime.UtcNow;
                row.LockedUntilUtc = null;
                row.LastError = null;
                metrics.RecordPublished();
                logger.LogInformation(
                    "Published product analytics event {EventId} ({Stream}/{EventType}) CorrelationId={CorrelationId}",
                    row.EventId, row.Stream, row.EventType, row.CorrelationId);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                row.AttemptCount += 1;
                row.LockedUntilUtc = null;
                row.LastError = ex.GetType().Name;
                if (row.AttemptCount >= options.MaxPublishAttempts)
                {
                    row.DeliveryStatus = ProductAnalyticsOutboxMessage.StatusDead;
                    metrics.RecordDeadLettered();
                }
                else
                {
                    var backoff = Math.Min(300, Math.Pow(2, row.AttemptCount) * 2);
                    row.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(backoff);
                    metrics.RecordRetry();
                }
            }
        }

        await db.SaveChangesAsync(CancellationToken.None);
        return true;
    }
}
