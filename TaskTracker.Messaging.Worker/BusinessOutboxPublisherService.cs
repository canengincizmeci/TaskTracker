using System.Diagnostics;
using TaskTracker.Messaging;

namespace TaskTracker.Messaging.Worker;

public sealed class BusinessOutboxPublisherService(BusinessOutboxStore store, IOutboxPublisher publisher,
    MessagingMetrics metrics, ILogger<BusinessOutboxPublisherService> logger) : BackgroundService
{
    public async Task<bool> PublishNextAsync(CancellationToken ct)
    {
        var item = await store.ClaimAsync(ct);
        if (item is null) return false;
        var start = Stopwatch.GetTimestamp();
        var confirmed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await publisher.PublishAsync(item.Message, item.DeliveryAttempt, timeout.Token);
            confirmed = true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            metrics.PublishFailures.Add(1);
            logger.LogWarning("Publish unconfirmed for {EventId} (attempt {Attempt}, {ErrorType})",
                item.Message.EventId, item.PublishAttempt, ex.GetType().Name);
        }
        finally { metrics.PublishDuration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }

        if (await store.SettleAsync(item, confirmed, ct) && confirmed)
            logger.LogInformation("Published invitation event {EventId}", item.Message.EventId);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextSample = DateTime.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (DateTime.UtcNow >= nextSample)
                {
                    metrics.ObserveBacklog(await store.BacklogAsync(stoppingToken));
                    nextSample = DateTime.UtcNow.AddSeconds(15);
                }
                if (await PublishNextAsync(stoppingToken)) continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Outbox cycle failed ({ErrorType}); claims recover by lease", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}
