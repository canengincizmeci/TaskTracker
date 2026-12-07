namespace TaskTracker.ProductAnalytics.Worker.Data.Entities;

public sealed class ProductAnalyticsSecurityAuditEvent
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string SchemaVersion { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? ActorPseudonym { get; set; }
    public string? CorrelationId { get; set; }
    public bool MlEligible { get; set; }
    public string RetentionCategory { get; set; } = "security_audit";
    public string PropertiesJson { get; set; } = "{}";

    public ProductAnalyticsEventReceipt? Receipt { get; set; }
}
