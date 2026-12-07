using System.Diagnostics.Metrics;

namespace TaskTracker.ProductAnalytics.Worker;

public sealed class ProductAnalyticsMetrics : IDisposable
{
    public const string MeterName = "TaskTracker.ProductAnalytics.Worker";

    private readonly Meter _meter = new(MeterName, "1.0.0");
    private readonly Counter<long> _published;
    private readonly Counter<long> _ingested;
    private readonly Counter<long> _deduplicated;
    private readonly Counter<long> _retried;
    private readonly Counter<long> _deadLettered;

    public ProductAnalyticsMetrics()
    {
        _published = _meter.CreateCounter<long>("product_analytics_outbox_published_total");
        _ingested = _meter.CreateCounter<long>("product_analytics_events_ingested_total");
        _deduplicated = _meter.CreateCounter<long>("product_analytics_events_deduplicated_total");
        _retried = _meter.CreateCounter<long>("product_analytics_worker_retries_total");
        _deadLettered = _meter.CreateCounter<long>("product_analytics_worker_dlq_total");
    }

    public void RecordPublished(int count = 1) => _published.Add(count);
    public void RecordIngested(int count = 1) => _ingested.Add(count);
    public void RecordDeduplicated(int count = 1) => _deduplicated.Add(count);
    public void RecordRetry(int count = 1) => _retried.Add(count);
    public void RecordDeadLettered(int count = 1) => _deadLettered.Add(count);

    public void Dispose() => _meter.Dispose();
}
