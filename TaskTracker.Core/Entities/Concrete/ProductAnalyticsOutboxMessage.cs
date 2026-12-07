namespace TaskTracker.Core.Entities.Concrete;

/// <summary>Durable outbox message for product analytics, workflow, system performance, and security/audit telemetry.</summary>
public class ProductAnalyticsOutboxMessage : IEntity
{
    public const string StatusPending = "Pending";
    public const string StatusPublished = "Published";
    public const string StatusDead = "Dead";
    public const string SuppressedReasonConsentWithdrawn = "consent_withdrawn";

    public const int MaxStreamLength = 32;
    public const int MaxEventTypeLength = 64;
    public const int MaxSchemaVersionLength = 16;
    public const int MaxSourceLength = 32;
    public const int MaxPseudonymLength = 64;
    public const int MaxCorrelationIdLength = 64;
    public const int MaxPolicyVersionLength = 32;
    public const int MaxStatusLength = 16;
    public const int MaxErrorLength = 256;

    public long Id { get; init; }
    public Guid EventId { get; init; }
    public required string Stream { get; init; }
    public required string EventType { get; init; }
    public required string SchemaVersion { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public DateTime ReceivedAtUtc { get; init; }
    public required string Source { get; init; }
    public string? ActorPseudonym { get; init; }
    public string? SessionPseudonym { get; init; }
    public string? CorrelationId { get; init; }
    public string? ConsentPolicyVersion { get; init; }
    public required string PayloadJson { get; init; }
    public required string DeliveryStatus { get; set; }
    public int AttemptCount { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public string? LastError { get; set; }
}
