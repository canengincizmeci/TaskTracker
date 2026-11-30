namespace TaskTracker.Core.Entities.Concrete;

/// <summary>A user's decision about ML use of their data for one collaborative task.</summary>
public class TaskCollaborativeMlConsentEvent : IEntity
{
    public const string CurrentPolicyVersion = "collaborative-1.0";

    public int Id { get; init; }
    public int TaskRequestId { get; init; }
    public TaskRequest TaskRequest { get; init; } = null!;
    public int ActorUserId { get; init; }
    public bool Granted { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public required DateTime AccessStartedAtUtc { get; init; }
    public required string PolicyVersion { get; init; }
}
