namespace TaskTracker.Core.Entities.Concrete;

/// <summary>A persisted domain event. SequenceNo is allocated before commit and is not a commit cursor.</summary>
public sealed class AnalyticsOutboxMessage : IEntity
{
    public long SequenceNo { get; init; }
    public Guid EventId { get; init; }
    public required string EventType { get; init; }
    public int SchemaVersion { get; init; }
    public required string AggregateType { get; init; }
    public int AggregateId { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public Guid CorrelationId { get; init; }
    public Guid CausationId { get; init; }
    public bool IsPriority { get; init; }
    public required string SourceType { get; init; }
    public required string SourceKey { get; init; }
    public required string Payload { get; init; }
    public string ProcessingStatus { get; private set; } = "pending";
    public int AttemptCount { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public Guid? LeaseOwner { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTime? LeaseExpiresAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public string? LastErrorCode { get; private set; }
}
