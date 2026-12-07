namespace TaskTracker.ProductAnalytics.Worker.Data.Entities;

public sealed class ProductAnalyticsSession
{
    public string SessionPseudonym { get; set; } = string.Empty;
    public string? ActorPseudonym { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime LastActivityAtUtc { get; set; }
    public DateTime? EndedAtUtc { get; set; }
    public double? DurationSeconds { get; set; }
    public int PageViewCount { get; set; }
    public int EventCount { get; set; }
}
