using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;

namespace TaskTracker.Analytics.Worker;

internal static class CheckpointParticipants
{
    private sealed record Provenance(int SourceId, int AggregateId, long Version, int?[] People);

    internal static async Task<int?[]?[]> ReadAsync(TaskTrackerDbContext context, int taskId,
        IReadOnlyList<SafeEvent> events, CancellationToken ct)
    {
        var result = new int?[]?[events.Count];
        foreach (var group in events.Select((item, index) => (item, index)).GroupBy(e => e.item.Envelope.SourceType))
        {
            var ids = group.Select(e => e.item.SourceId).Distinct().ToArray();
            var rows = await Query(context, taskId, group.Key, ids).ToArrayAsync(ct);
            var byIdentity = rows.ToDictionary(x => (x.SourceId, x.AggregateId, x.Version));
            foreach (var (item, index) in group)
                result[index] = byIdentity.GetValueOrDefault((item.SourceId, item.Envelope.AggregateId, item.SubTaskVersion))?.People;
        }
        return result;
    }

    private static IQueryable<Provenance> Query(TaskTrackerDbContext db, int taskId, string type, int[] ids) => type switch
    {
        "TaskActivities" => db.TaskActivities.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new Provenance(a.Id, taskId, 0, new int?[] { a.ActorUserId, a.TargetUserId,
                a.Invitation == null ? null : a.Invitation.InvitedUserId,
                a.Invitation == null ? null : a.Invitation.InvitedByUserId,
                a.Submission == null ? null : a.Submission.SubmittedByUserId, a.Review == null ? null : a.Review.ReviewerUserId })),
        "TaskPlanningSnapshots" => db.TaskPlanningSnapshots.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new Provenance(a.Id, taskId, 0, new int?[] { a.TaskRequest.OwnerId })),
        "TaskPlanningRevisions" => db.TaskPlanningRevisions.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new Provenance(a.Id, taskId, 0, new int?[] { a.ChangedByUserId })),
        "SubTaskActivities" => db.SubTaskActivities.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new Provenance(a.Id, a.SubTaskId, 0, new int?[] { a.ActorUserId, a.TargetUserId,
                a.Submission == null ? null : a.Submission.SubmittedByUserId, a.Review == null ? null : a.Review.ReviewerUserId })),
        "SubTaskPlanningSnapshots" => db.SubTaskPlanningSnapshots.Where(a => a.TaskRequestId == taskId && ids.Contains(a.SubTaskId))
            .Select(a => new Provenance(a.SubTaskId, a.SubTaskId, 0, new int?[] { a.CreatedByUserId, a.InitialPlan.AssigneeUserId })),
        "SubTaskPlanningRevisions" => db.SubTaskPlanningRevisions.Where(a => a.TaskRequestId == taskId && ids.Contains(a.SubTaskId))
            .Select(a => new Provenance(a.SubTaskId, a.SubTaskId, a.SubTaskVersion,
                new int?[] { a.ChangedByUserId, a.Before.AssigneeUserId, a.After.AssigneeUserId })),
        "TaskMessages" => db.TaskMessages.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new Provenance(a.Id, taskId, 0, new int?[] { a.SenderUserId })),
        "TaskAttachments" => db.TaskAttachments.Where(a => a.TaskRequestId == taskId && ids.Contains(a.Id))
            .Select(a => new Provenance(a.Id, taskId, 0, new int?[] { a.UploaderUserId, a.DeletedByUserId,
                a.TaskMessage == null ? null : a.TaskMessage.SenderUserId,
                a.TaskSubmission == null ? null : a.TaskSubmission.SubmittedByUserId,
                a.SubTaskSubmission == null ? null : a.SubTaskSubmission.SubmittedByUserId })),
        _ => throw new InvalidAnalyticsEventException("unsupported_checkpoint_provenance")
    };
}
