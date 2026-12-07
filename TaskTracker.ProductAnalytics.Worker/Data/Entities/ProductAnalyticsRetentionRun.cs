namespace TaskTracker.ProductAnalytics.Worker.Data.Entities;

public sealed class ProductAnalyticsRetentionRun
{
    public Guid RunId { get; set; }
    public DateTime ExecutedAtUtc { get; set; }
    public int DeletedRawEvents { get; set; }
    public string? Notes { get; set; }
}
