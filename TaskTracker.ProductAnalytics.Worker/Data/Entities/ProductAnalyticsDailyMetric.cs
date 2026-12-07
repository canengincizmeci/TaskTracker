namespace TaskTracker.ProductAnalytics.Worker.Data.Entities;

public sealed class ProductAnalyticsDailyMetric
{
    public DateOnly MetricDate { get; set; }
    public string Stream { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string DimensionKey { get; set; } = string.Empty;
    public int EventCount { get; set; }
    public int ErrorCount { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
