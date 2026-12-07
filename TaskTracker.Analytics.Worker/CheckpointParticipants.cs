using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.DataAccess.Concrete.EfCore;

namespace TaskTracker.Analytics.Worker;

internal sealed record EventProvenance(
    int?[] People,
    int? SubTaskId = null,
    int? AssignmentId = null,
    bool RequiresAssignmentId = false,
    int? SubTaskSubmissionId = null);

internal static class CheckpointParticipants
{
    private sealed record ProvenanceRow(
        int SourceId,
        int AggregateId,
        long Version,
        int?[] People,
        int? SubTaskId = null,
        int? AssignmentId = null,
        bool RequiresAssignmentId = false,
        int? SubTaskSubmissionId = null);

    internal static async Task<EventProvenance?[]> ReadAsync(TaskTrackerDbContext context, int taskId,
        IReadOnlyList<SafeEvent> events, CancellationToken ct)
    {
        var result = new EventProvenance?[events.Count];
        foreach (var group in events.Select((item, index) => (item, index)).GroupBy(e => e.item.Envelope.SourceType))
        {
            var ids = group.Select(e => e.item.SourceId).Distinct().ToArray();
            var rows = await Query(context, taskId, group.Key, ids).ToArrayAsync(ct);
            var byIdentity = rows.ToDictionary(x => (x.SourceId, x.AggregateId, x.Version));
            foreach (var (item, index) in group)
            {
                var row = byIdentity.GetValueOrDefault((item.SourceId, item.Envelope.AggregateId, item.SubTaskVersion));
                if (row is not null)
                    result[index] = new EventProvenance(row.People, row.SubTaskId, row.AssignmentId, row.RequiresAssignmentId, row.SubTaskSubmissionId);
            }
        }
        return result;
    }

    private static IQueryable<ProvenanceRow> Query(TaskTrackerDbContext db, int taskId, string type, int[] ids) => type switch
    {
        "TaskActivities" => db.TaskActivities.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new ProvenanceRow(a.Id, taskId, 0, new int?[] { a.ActorUserId, a.TargetUserId,
                a.Invitation == null ? null : a.Invitation.InvitedUserId,
                a.Invitation == null ? null : a.Invitation.InvitedByUserId,
                a.Submission == null ? null : a.Submission.SubmittedByUserId, a.Review == null ? null : a.Review.ReviewerUserId })),
        "TaskPlanningSnapshots" => db.TaskPlanningSnapshots.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new ProvenanceRow(a.Id, taskId, 0, new int?[] { a.TaskRequest.OwnerId })),
        "TaskPlanningRevisions" => db.TaskPlanningRevisions.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new ProvenanceRow(a.Id, taskId, 0, new int?[] { a.ChangedByUserId })),
        "SubTaskActivities" => db.SubTaskActivities.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new ProvenanceRow(
                a.Id,
                a.SubTaskId,
                0,
                new int?[] { a.ActorUserId, a.TargetUserId,
                    a.Submission == null ? null : a.Submission.SubmittedByUserId, a.Review == null ? null : a.Review.ReviewerUserId },
                a.SubTaskId,
                a.AssignmentId ?? (a.Submission == null ? null : a.Submission.AssignmentId),
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.UserAssigned ||
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.UserUnassigned ||
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.WorkStarted ||
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.SubmissionCreated ||
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.ChangesRequested ||
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.SubmissionApproved ||
                a.ActivityType == Core.Utilities.Enums.TaskActivityType.ResponsibilityReset ||
                a.ActorUserId != a.TaskRequest.OwnerId)),
        "SubTaskPlanningSnapshots" => db.SubTaskPlanningSnapshots.Where(a => a.TaskRequestId == taskId && ids.Contains(a.SubTaskId))
            .Select(a => new ProvenanceRow(
                a.SubTaskId,
                a.SubTaskId,
                0,
                new int?[] { a.CreatedByUserId, a.InitialPlan.AssigneeUserId },
                a.SubTaskId,
                null,
                a.InitialPlan.AssigneeUserId != null || a.CreatedByUserId != a.SubTask.TaskRequest.OwnerId)),
        "SubTaskPlanningRevisions" => db.SubTaskPlanningRevisions.Where(a => a.TaskRequestId == taskId && ids.Contains(a.SubTaskId))
            .Select(a => new ProvenanceRow(
                a.SubTaskId,
                a.SubTaskId,
                a.SubTaskVersion,
                new int?[] { a.ChangedByUserId, a.Before.AssigneeUserId, a.After.AssigneeUserId },
                a.SubTaskId,
                null,
                a.Before.AssigneeUserId != null || a.After.AssigneeUserId != null || a.ChangedByUserId != a.SubTask.TaskRequest.OwnerId)),
        "TaskMessages" => db.TaskMessages.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new ProvenanceRow(a.Id, taskId, 0, new int?[] { a.SenderUserId })),
        "TaskAttachments" => db.TaskAttachments.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new ProvenanceRow(
                a.Id,
                taskId,
                0,
                new int?[] { a.UploaderUserId, a.DeletedByUserId,
                    a.TaskMessage == null ? null : a.TaskMessage.SenderUserId,
                    a.TaskSubmission == null ? null : a.TaskSubmission.SubmittedByUserId,
                    a.SubTaskSubmission == null ? null : a.SubTaskSubmission.SubmittedByUserId },
                a.SubTaskSubmission == null ? null : a.SubTaskSubmission.SubTaskId,
                a.SubTaskSubmission == null ? null : a.SubTaskSubmission.AssignmentId,
                a.SubTaskSubmissionId != null,
                a.SubTaskSubmissionId)),
        _ => throw new InvalidAnalyticsEventException("unsupported_checkpoint_provenance")
    };
}
