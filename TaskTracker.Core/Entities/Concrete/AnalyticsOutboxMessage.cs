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
}
