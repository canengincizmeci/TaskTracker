namespace TaskTracker.Core.Entities.Concrete;

/// <summary>Represents an immutable working-access epoch boundary for a user on a task.</summary>
public class TaskWorkingAccessEpoch : IEntity
{
    public const int MaxTransitionTypeLength = 32;
    public const int MaxSourceTransitionTypeLength = 64;

    public const string TaskCreated = "task_created";
    public const string InvitationAccepted = "invitation_accepted";
    public const string WorkspaceJoined = "workspace_joined";
    public const string PermissionUpgraded = "permission_upgraded";
    public const string PermissionDowngraded = "permission_downgraded";
    public const string ParticipantRemoved = "participant_removed";
    public const string WorkspaceMemberRemoved = "workspace_member_removed";

    public int Id { get; init; }
    public int TaskRequestId { get; init; }
    public TaskRequest TaskRequest { get; init; } = null!;
    public int? WorkspaceId { get; init; }
    public int UserId { get; init; }
    public int EpochSequence { get; init; }
    public DateTime AccessStartedAtUtc { get; init; }
    public DateTime? AccessEndedAtUtc { get; init; }
    public required string TransitionType { get; init; }
    public string? SourceTransitionType { get; init; }
    public int? SourceTransitionId { get; init; }
}
