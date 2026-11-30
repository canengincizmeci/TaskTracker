using System.Diagnostics.Metrics;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TaskTracker.Analytics.Worker;

public sealed class WorkerTelemetry : IDisposable
{
    private readonly Meter meter = new("TaskTracker.Analytics.Worker");
    private readonly Histogram<double> latency;
    private readonly Histogram<double> processing;
    private readonly Counter<long> outcomes;
    private Backlog? backlog;
    private long totalProcessed;
    private long totalLatencyMilliseconds;
    private long lastProcessingMilliseconds;

    public WorkerTelemetry()
    {
        latency = meter.CreateHistogram<double>("analytics.delivery.lag", "s");
        processing = meter.CreateHistogram<double>("analytics.processing.duration", "s");
        outcomes = meter.CreateCounter<long>("analytics.processing.outcomes");
        meter.CreateObservableGauge("analytics.backlog.pending", () => Volatile.Read(ref backlog)?.Pending ?? 0);
        meter.CreateObservableGauge("analytics.backlog.processing", () => Volatile.Read(ref backlog)?.Processing ?? 0);
        meter.CreateObservableGauge("analytics.backlog.awaiting_consent", () => Volatile.Read(ref backlog)?.AwaitingConsent ?? 0);
        meter.CreateObservableGauge("analytics.backlog.failed", () => Volatile.Read(ref backlog)?.Failed ?? 0);
        meter.CreateObservableGauge("analytics.backlog.oldest", () => Volatile.Read(ref backlog)?.OldestPendingSeconds ?? 0, "s");
        meter.CreateObservableGauge("analytics.backlog.revocations", () => Volatile.Read(ref backlog)?.PendingRevocations ?? 0);
    }

    public void SetBacklog(Backlog value) => Volatile.Write(ref backlog, value);

    public void Record(string outcome, TimeSpan elapsed, DateTime occurredAt)
    {
        var lag = Math.Max(0, (DateTime.UtcNow - occurredAt).TotalSeconds);
        outcomes.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        processing.Record(elapsed.TotalSeconds);
        latency.Record(lag);
        Interlocked.Exchange(ref lastProcessingMilliseconds, (long)elapsed.TotalMilliseconds);
        Interlocked.Add(ref totalLatencyMilliseconds, (long)(lag * 1000));
        Interlocked.Increment(ref totalProcessed);
    }

    public object Snapshot()
    {
        var total = Interlocked.Read(ref totalProcessed);
        return new
        {
            Backlog = Volatile.Read(ref backlog),
            ProcessedAttempts = total,
            LastProcessingMilliseconds = Interlocked.Read(ref lastProcessingMilliseconds),
            MeanDeliveryLagMilliseconds = total == 0 ? 0 : Interlocked.Read(ref totalLatencyMilliseconds) / total
        };
    }

    public void Dispose() => meter.Dispose();
}

public sealed class WorkerHealthCheck(OutboxStore source, AnalyticsStore target) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var failedWithdrawal = await source.HasFailedWithdrawalAsync(timeout.Token);
            await target.CheckAsync(timeout.Token);
            if (failedWithdrawal)
                return HealthCheckResult.Unhealthy("A consent withdrawal requires operator attention.");
            return HealthCheckResult.Healthy();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("An analytics database dependency is unavailable.");
        }
    }
}
