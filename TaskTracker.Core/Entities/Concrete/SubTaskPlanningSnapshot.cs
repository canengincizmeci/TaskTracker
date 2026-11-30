namespace TaskTracker.Core.Entities.Concrete;

/// <summary>The initial plan recorded when the subtask is created.</summary>
public class SubTaskPlanningSnapshot : IEntity
{
    public int SubTaskId { get; init; }
    public int TaskRequestId { get; init; }
    public int CreatedByUserId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public int InitialUtcOffsetMinutes { get; init; }
    public required SubTaskPlan InitialPlan { get; init; }
    public SubTask SubTask { get; init; } = null!;
    public User CreatedByUser { get; init; } = null!;
}
