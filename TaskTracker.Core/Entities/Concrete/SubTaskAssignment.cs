using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Core.Entities.Concrete;

public sealed class SubTaskAssignment : IEntity
{
    public int Id { get; init; }
    public int SubTaskId { get; init; }
    public SubTask SubTask { get; init; } = null!;
    public int UserId { get; init; }
    public User User { get; init; } = null!;
    public int? AssignedByUserId { get; init; }
    public DateTime? AssignedAtUtc { get; init; }
    public int? RemovedByUserId { get; set; }
    public DateTime? RemovedAtUtc { get; set; }
    public string? RemovalReason { get; set; }
    public TaskStatus Status { get; set; } = TaskStatus.Pending;
}
