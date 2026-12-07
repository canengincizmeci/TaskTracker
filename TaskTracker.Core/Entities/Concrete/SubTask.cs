using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Core.Entities.Concrete;

public class SubTask : IEntity
{
    public const int MaxTitleLength = TaskRequest.MaxTitleLength;
    public const int MaxDescriptionLength = TaskRequest.MaxDescriptionLength;

    public int Id { get; set; }
    public int TaskRequestId { get; init; }
    public int CreatedByUserId { get; init; }
    public int? AssigneeUserId { get; set; }
    public long Version { get; private set; }
    public required string Title { get; set; }
    public required string Description { get; set; }
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    public TaskStatus Status { get; set; } = TaskStatus.Pending;
    public DateOnly? DueDate { get; set; }
    public bool Activity { get; set; } = true;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
    public int? DeletedByUserId { get; set; }
    public TaskRequest TaskRequest { get; init; } = null!;
    public User CreatedByUser { get; init; } = null!;
    public User? Assignee { get; set; }
    public User? DeletedByUser { get; set; }
    public ICollection<SubTaskAssignment> Assignments { get; } = new List<SubTaskAssignment>();

    public SubTaskAssignment? ActiveAssignment(int userId) =>
        Assignments.SingleOrDefault(x => x.UserId == userId && x.RemovedAtUtc == null);

    public bool AssignmentHasMultipleActiveUsers() => Assignments.Count(x => x.RemovedAtUtc == null) > 1;

    public bool HasPendingReviewFrom(int userId) => Status == TaskStatus.InReview &&
        (Assignments.Count == 0 ? AssigneeUserId == userId : ActiveAssignment(userId)?.Status == TaskStatus.InReview);

    public bool CanSubmitWork(int userId) => Assignments.Count == 0
        ? AssigneeUserId == userId && Status == TaskStatus.InProgress
        : ActiveAssignment(userId)?.Status == TaskStatus.InProgress &&
          Status is TaskStatus.InProgress or TaskStatus.InReview;

    public void ChangeParticipantStatus(SubTaskAssignment assignment, TaskStatus status)
    {
        assignment.Status = status;
        var active = Assignments.Where(x => x.RemovedAtUtc == null).ToArray();
        Status = active.Length > 0 && active.All(x => x.Status == TaskStatus.Completed) ? TaskStatus.Completed
            : active.Any(x => x.Status == TaskStatus.InReview) ? TaskStatus.InReview
            : active.Any(x => x.Status != TaskStatus.Pending) ? TaskStatus.InProgress
            : TaskStatus.Pending;
    }
}
