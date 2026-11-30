using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.Core.Entities.Concrete;

public sealed record SubTaskPlan
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public TaskPriority Priority { get; init; }
    public DateOnly? DueDate { get; init; }
    public int? AssigneeUserId { get; init; }

    public static SubTaskPlan Capture(SubTask subTask) => new()
    {
        Title = subTask.Title,
        Description = subTask.Description,
        Priority = subTask.Priority,
        DueDate = subTask.DueDate,
        AssigneeUserId = subTask.AssigneeUserId
    };
}
