namespace TaskTracker.Core.Entities.Concrete;

/// <summary>A persisted domain event. SequenceNo is allocated before commit and is not a commit cursor.</summary>
public sealed class AnalyticsOutboxMessage : IEntity
{
    // Retain every transition used by the consent epoch or awaiting-consent wake-up logic.
    public const string RetentionCandidatePredicate = """
        "ProcessingStatus" IN ('delivered', 'suppressed') AND "ProcessedAtUtc" IS NOT NULL
        AND "SourceType" NOT IN ('TaskMlConsentEvents', 'TaskCollaborativeMlConsentEvents', 'WorkspaceMembers', 'SubTaskParticipationConsentEvents', 'TaskWorkingAccessEpochs')
        AND "EventType" NOT IN ('task.activity.TaskDeleted', 'task.activity.ParticipantRemoved', 'task.activity.InvitationAccepted', 'task.activity.InvitationRejected', 'task.activity.InvitationCancelled', 'task.ml_consent.granted', 'task.ml_consent.revoked', 'task.collaborative_ml_consent.granted', 'task.collaborative_ml_consent.revoked', 'task.consent_scope.invalidated', 'subtask.participation_consent.granted', 'subtask.participation_consent.revoked', 'task.working_access.epoch_reset', 'task.working_access.epoch_opened')
        """;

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
