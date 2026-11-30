namespace TaskTracker.Core.Entities.Concrete;

/// <summary>A plan change. For a legacy subtask, Before records only the state observed at this change.</summary>
public class SubTaskPlanningRevision : IEntity
{
    public int SubTaskId { get; init; }
    public int TaskRequestId { get; init; }
    // The resulting workflow version. Versions with no plan change have no revision.
    public long SubTaskVersion { get; init; }
    public int ChangedByUserId { get; init; }
    public DateTime ChangedAtUtc { get; init; } = DateTime.UtcNow;
    public required SubTaskPlan Before { get; init; }
    public required SubTaskPlan After { get; init; }
    public SubTask SubTask { get; init; } = null!;
    public User ChangedByUser { get; init; } = null!;
}
