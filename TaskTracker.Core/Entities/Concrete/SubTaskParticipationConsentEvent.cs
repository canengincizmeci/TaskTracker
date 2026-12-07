namespace TaskTracker.Core.Entities.Concrete;

/// <summary>An immutable participant ML consent decision scoped to a specific SubTaskAssignment period.</summary>
public class SubTaskParticipationConsentEvent : IEntity
{
    public const string CurrentPolicyVersion = "participation-1.0";
    public const int MaxPolicyVersionLength = 32;
    public const int MaxEventTypeLength = 16;

    public const string EventGranted = "granted";
    public const string EventRevoked = "revoked";

    public int Id { get; init; }
    public int TaskRequestId { get; init; }
    public TaskRequest TaskRequest { get; init; } = null!;
    public int SubTaskId { get; init; }
    public SubTask SubTask { get; init; } = null!;
    public int SubTaskAssignmentId { get; init; }
    public SubTaskAssignment SubTaskAssignment { get; init; } = null!;
    public int ActorUserId { get; init; }
    public int? WorkingAccessEpochId { get; init; }
    public TaskWorkingAccessEpoch? WorkingAccessEpoch { get; init; }
    public bool Granted { get; init; }
    public required string EventType { get; init; }
    public required string PolicyVersion { get; init; }
    public DateTime OccurredAtUtc { get; init; }
}
