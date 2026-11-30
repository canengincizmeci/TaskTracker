using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace TaskTracker.Analytics.Worker;

public sealed class AnalyticsWorker(OutboxStore source, EventDelivery delivery, WorkerTelemetry telemetry,
    IOptions<WorkerOptions> settings, ILogger<AnalyticsWorker> logger) : BackgroundService
{
    private readonly WorkerOptions options = settings.Value;
    private readonly Guid owner = Guid.NewGuid();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Analytics worker {LeaseOwner} started with {Concurrency} delivery slots", owner, options.Concurrency);
        var refreshAt = DateTime.MinValue;
        var consecutivePollFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMilliseconds(options.PollMilliseconds);
            try
            {
                if (DateTime.UtcNow >= refreshAt)
                {
                    refreshAt = DateTime.UtcNow.AddSeconds(options.MetricsIntervalSeconds);
                    await RefreshBacklogAsync(stoppingToken);
                }

                // Lease only work that can start immediately, so queued items do not consume their lease in memory.
                var events = await source.ClaimAsync(owner, Math.Min(options.BatchSize, options.Concurrency), stoppingToken);
                consecutivePollFailures = 0;
                if (events.Count > 0)
                {
                    await Parallel.ForEachAsync(events, new ParallelOptions
                    {
                        CancellationToken = stoppingToken, MaxDegreeOfParallelism = options.Concurrency
                    }, ProcessOneAsync);
                    delay = TimeSpan.Zero;
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                delay = options.RetryDelay(++consecutivePollFailures, Random.Shared.NextDouble());
                logger.LogWarning("Analytics poll failed with {FailureCode}. Retrying in {DelayMilliseconds} ms",
                    FailureCode(ex), delay.TotalMilliseconds);
            }
            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task RefreshBacklogAsync(CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            telemetry.SetBacklog(await source.ReadBacklogAsync(deadline.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Analytics backlog sampling failed with {FailureCode}", FailureCode(ex));
        }
    }

    public async ValueTask ProcessOneAsync(ClaimedEvent item, CancellationToken stoppingToken)
    {
        var timer = Stopwatch.StartNew();
        DeliveryResult result;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(options.ProcessingTimeoutSeconds));
            result = await delivery.ProcessDetailedAsync(item, deadline.Token);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            var code = FailureCode(ex);
            try
            {
                var next = await source.FailAsync(item, code, ex is InvalidAnalyticsEventException, stoppingToken);
                telemetry.Record(next ?? "lease_lost", timer.Elapsed, item.OccurredAtUtc);
                logger.LogWarning("Analytics event {EventId} attempt {Attempt} ended as {State} with {FailureCode}",
                    item.EventId, item.AttemptCount, next ?? "lease_lost", code);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogUncertainSettlement(item, timer);
            }
            return;
        }

        using var settlementCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var outcome = result.Outcome;
            var settled = outcome == DeliveryOutcome.AwaitingConsent
                ? await source.HoldForConsentAsync(item, result.TaskId, result.ObservedTransitions,
                    item.OccurredAtUtc.Add(options.ConsentRetentionWindow), settlementCts.Token)
                : await source.CompleteAsync(item, outcome == DeliveryOutcome.Suppressed, settlementCts.Token);
            telemetry.Record(settled ? outcome.ToString() : "lease_lost", timer.Elapsed, item.OccurredAtUtc);
            logger.LogDebug("Analytics event {EventId} produced {Outcome} with settlement {Settled}", item.EventId, outcome, settled);
        }
        catch (Exception)
        {
            // Target may already have committed. Leave the lease to expire and replay the durable receipt.
            LogUncertainSettlement(item, timer);
        }
    }

    private void LogUncertainSettlement(ClaimedEvent item, Stopwatch timer)
    {
        telemetry.Record("settlement_uncertain", timer.Elapsed, item.OccurredAtUtc);
        logger.LogWarning("Analytics event {EventId} could not settle attempt {Attempt}. Lease recovery will retry it",
            item.EventId, item.AttemptCount);
    }

    private static string FailureCode(Exception exception) => exception switch
    {
        InvalidAnalyticsEventException invalid => invalid.Code,
        PostgresException postgres => $"postgres_{postgres.SqlState}",
        NpgsqlException => "database_unavailable",
        OperationCanceledException or TimeoutException => "processing_timeout",
        _ => "processing_error"
    };
}
