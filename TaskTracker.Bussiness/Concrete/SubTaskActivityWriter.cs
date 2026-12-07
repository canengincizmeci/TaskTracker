using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Bussiness.Concrete;

internal static class SubTaskActivityWriter
{
    internal static Task WriteAsync(IUnitOfWork unitOfWork, SubTask subTask, int actorId, TaskActivityType type,
        int? targetUserId = null, TaskStatus? from = null, TaskStatus? to = null,
        SubTaskSubmission? submission = null, SubTaskSubmissionReview? review = null,
        SubTaskAssignment? assignment = null, DateTime? occurredAt = null) =>
        unitOfWork.GetRepository<SubTaskActivity>().AddAsync(new SubTaskActivity
        {
            SubTask = subTask, TaskRequestId = subTask.TaskRequestId, ActorUserId = actorId,
            ActivityType = type, TargetUserId = targetUserId, FromStatus = from, ToStatus = to,
            Submission = submission, Review = review, Assignment = assignment, CreatedAt = occurredAt ?? DateTime.UtcNow
        });

    internal static async Task SetAssigneeAsync(IUnitOfWork unitOfWork, SubTask subTask, int actorId,
        int? assigneeId)
    {
        if (subTask.Assignments.Count > 0 || subTask.AssigneeUserId is null && assigneeId.HasValue)
        {
            await SetParticipantsAsync(unitOfWork, subTask, actorId, assigneeId.HasValue ? [assigneeId.Value] : [],
                "Responsibility changed.");
            return;
        }
        if (subTask.AssigneeUserId == assigneeId) return;
        var before = SubTaskPlan.Capture(subTask);
        var previous = subTask.AssigneeUserId;
        subTask.AssigneeUserId = assigneeId;
        if (previous.HasValue)
            await WriteAsync(unitOfWork, subTask, actorId, TaskActivityType.UserUnassigned, previous);
        if (subTask.Status == TaskStatus.InProgress)
        {
            subTask.Status = TaskStatus.Pending;
            await WriteAsync(unitOfWork, subTask, actorId, TaskActivityType.ResponsibilityReset,
                from: TaskStatus.InProgress, to: TaskStatus.Pending);
        }
        if (assigneeId.HasValue)
            await WriteAsync(unitOfWork, subTask, actorId, TaskActivityType.UserAssigned, assigneeId);
        await SubTaskPlanningHistoryWriter.WriteRevisionAsync(unitOfWork, subTask, actorId, before);
    }

    internal static async Task SetParticipantsAsync(IUnitOfWork unitOfWork, SubTask child, int actor,
        IReadOnlyCollection<int> users, string removalReason, bool capturePlanning = true, bool recordMembership = true)
    {
        var current = child.Assignments.Where(x => x.RemovedAtUtc == null).Select(x => x.UserId).ToHashSet();
        if (child.Assignments.Count == 0 && child.AssigneeUserId is int previousUser)
            current.Add(previousUser);
        if (current.SetEquals(users)) return;
        var before = SubTaskPlan.Capture(child);
        var now = DateTime.UtcNow;
        if (child.Assignments.Count == 0 && child.AssigneeUserId is int legacy)
            child.Assignments.Add(new SubTaskAssignment
            {
                SubTask = child, UserId = legacy, Status = child.Status == TaskStatus.Cancelled ? TaskStatus.Pending : child.Status
            });
        var active = child.Assignments.Where(x => x.RemovedAtUtc == null).ToArray();
        var removed = active.Where(x => !users.Contains(x.UserId)).ToArray();
        var previousStatus = child.Status;
        if (capturePlanning && previousStatus is TaskStatus.Pending or TaskStatus.InProgress or TaskStatus.InReview)
        {
            var remaining = active.Where(x => users.Contains(x.UserId)).ToArray();
            child.Status = remaining.Any(x => x.Status == TaskStatus.InReview) ? TaskStatus.InReview
                : remaining.Any(x => x.Status != TaskStatus.Pending) ? TaskStatus.InProgress : TaskStatus.Pending;
        }
        foreach (var assignment in removed)
        {
            assignment.RemovedAtUtc = now;
            assignment.RemovedByUserId = actor;
            assignment.RemovalReason = removalReason;
            if (recordMembership)
            {
                // The command can end the aggregate review state without creating a review decision.
                var closesReview = previousStatus == TaskStatus.InReview && child.Status != previousStatus &&
                    assignment == removed[^1];
                await WriteAsync(unitOfWork, child, actor, TaskActivityType.UserUnassigned, assignment.UserId,
                    from: closesReview ? previousStatus : null, to: closesReview ? child.Status : null,
                    assignment: assignment, occurredAt: now);
            }
        }
        foreach (var user in users.Where(id => active.All(x => x.UserId != id)))
        {
            var assignment = new SubTaskAssignment
            {
                SubTask = child, UserId = user, AssignedByUserId = actor, AssignedAtUtc = now
            };
            child.Assignments.Add(assignment);
            if (recordMembership)
                await WriteAsync(unitOfWork, child, actor, TaskActivityType.UserAssigned, user,
                    assignment: assignment, occurredAt: now);
        }

        // Preserve the old scalar solely as the zero-or-one projection for older clients.
        child.AssigneeUserId = users.Count == 1 ? users.Single() : null;
        if (capturePlanning && previousStatus == TaskStatus.InProgress && child.Status == TaskStatus.Pending)
            await WriteAsync(unitOfWork, child, actor, TaskActivityType.ResponsibilityReset, from: previousStatus, to: child.Status);
        if (capturePlanning)
            await SubTaskPlanningHistoryWriter.WriteRevisionAsync(unitOfWork, child, actor, before);
    }

    internal static Task ReleaseParticipantAsync(IUnitOfWork unitOfWork, SubTask child, int actor, int userId) =>
        child.Assignments.Count == 0 ? SetAssigneeAsync(unitOfWork, child, actor, null)
        : SetParticipantsAsync(unitOfWork, child, actor, child.Assignments
            .Where(x => x.RemovedAtUtc == null && x.UserId != userId).Select(x => x.UserId).ToArray(), "Working access revoked.");
}
