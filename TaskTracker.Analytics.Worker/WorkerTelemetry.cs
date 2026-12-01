using System.Diagnostics.Metrics;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TaskTracker.Analytics.Worker;

public sealed class WorkerTelemetry : IDisposable
{
    private readonly Meter meter = new("TaskTracker.Analytics.Worker");
    private readonly Histogram<double> latency;
    private readonly Histogram<double> processing;
    private readonly Counter<long> outcomes;
    private readonly Counter<long> delivered;
    private readonly Counter<long> retries;
    private readonly Counter<long> cleaned;
    private Backlog? backlog;
    private long totalProcessed;
    private long totalLatencyMilliseconds;
    private long lastProcessingMilliseconds;
    private long deliveryCount;
    private long retryCount;
    private long cleanupCount;
    private long lastCleanupTicks;
    private long claims;
    private int lastClaimSize;
    private int circuitState = (int)CircuitState.HalfOpen;
    private readonly long started = Environment.TickCount64;

    public WorkerTelemetry()
    {
        latency = meter.CreateHistogram<double>("analytics.delivery.lag", "s");
        processing = meter.CreateHistogram<double>("analytics.processing.duration", "s");
        outcomes = meter.CreateCounter<long>("analytics.processing.outcomes");
        delivered = meter.CreateCounter<long>("analytics.delivery.count");
        retries = meter.CreateCounter<long>("analytics.retry.count");
        cleaned = meter.CreateCounter<long>("analytics.cleanup.rows");
        meter.CreateObservableGauge("analytics.target.circuit", () => Volatile.Read(ref circuitState));
        meter.CreateObservableGauge("analytics.backlog.pending", () => Volatile.Read(ref backlog)?.Pending ?? 0);
        meter.CreateObservableGauge("analytics.backlog.processing", () => Volatile.Read(ref backlog)?.Processing ?? 0);
        meter.CreateObservableGauge("analytics.backlog.awaiting_consent", () => Volatile.Read(ref backlog)?.AwaitingConsent ?? 0);
        meter.CreateObservableGauge("analytics.backlog.failed", () => Volatile.Read(ref backlog)?.Failed ?? 0);
        meter.CreateObservableGauge("analytics.backlog.oldest", () => Volatile.Read(ref backlog)?.OldestPendingSeconds ?? 0, "s");
        meter.CreateObservableGauge("analytics.backlog.revocations", () => Volatile.Read(ref backlog)?.PendingRevocations ?? 0);
    }

    public void SetBacklog(Backlog value) => Volatile.Write(ref backlog, value);
    public void SetCircuit(CircuitState value) => Volatile.Write(ref circuitState, (int)value);

    public void RecordClaim(int count)
    {
        Interlocked.Increment(ref claims);
        Volatile.Write(ref lastClaimSize, count);
    }

    public void RecordCleanup(int count)
    {
        cleaned.Add(count);
        Interlocked.Add(ref cleanupCount, count);
        Interlocked.Exchange(ref lastCleanupTicks, DateTime.UtcNow.Ticks);
    }

    public void Record(string outcome, TimeSpan elapsed, DateTime occurredAt)
    {
        var lag = Math.Max(0, (DateTime.UtcNow - occurredAt).TotalSeconds);
        if (outcome == nameof(DeliveryOutcome.Delivered))
        {
            delivered.Add(1);
            Interlocked.Increment(ref deliveryCount);
        }
        if (outcome == "pending")
        {
            retries.Add(1);
            Interlocked.Increment(ref retryCount);
        }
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
        var deliveredCount = Interlocked.Read(ref deliveryCount);
        var cleanupTicks = Interlocked.Read(ref lastCleanupTicks);
        return new
        {
            Backlog = Volatile.Read(ref backlog),
            ProcessedAttempts = total,
            Delivered = deliveredCount,
            DeliveryPerSecond = deliveredCount / Math.Max(1, (Environment.TickCount64 - started) / 1000.0),
            Retries = Interlocked.Read(ref retryCount),
            Claims = Interlocked.Read(ref claims),
            LastClaimSize = Volatile.Read(ref lastClaimSize),
            TargetCircuitState = ((CircuitState)Volatile.Read(ref circuitState)).ToString(),
            CleanedRows = Interlocked.Read(ref cleanupCount),
            LastCleanupUtc = cleanupTicks == 0 ? (DateTime?)null : new DateTime(cleanupTicks, DateTimeKind.Utc),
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var sourceCheck = ProbeAsync(async () => !await source.HasFailedWithdrawalAsync(timeout.Token));
        var targetCheck = ProbeAsync(async () =>
        {
            await target.CheckAsync(timeout.Token);
            return true;
        });
        await Task.WhenAll(sourceCheck, targetCheck);
        cancellationToken.ThrowIfCancellationRequested();
        var data = new Dictionary<string, object>
        {
            ["sourceReady"] = sourceCheck.Result.HasValue,
            ["targetReady"] = targetCheck.Result == true,
            ["failedWithdrawal"] = sourceCheck.Result == false
        };
        return sourceCheck.Result == true && targetCheck.Result == true
            ? HealthCheckResult.Healthy(data: data)
            : HealthCheckResult.Unhealthy("An analytics dependency or withdrawal requires attention.", data: data);
    }

    private static async Task<bool?> ProbeAsync(Func<Task<bool>> probe)
    {
        try { return await probe(); }
        catch (Exception) { return null; }
    }
}
