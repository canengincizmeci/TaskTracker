using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;

namespace TaskTracker.Analytics.Worker;

public sealed class ProcessProjectionStore(KnowledgeCheckpointStore checkpoints)
{
    public async Task<ProcessProjection> ReadAsync(KnowledgeScope scope, Guid checkpointId,
        DateTime? predictionAtUtc = null, CancellationToken ct = default)
    {
        var (prefix, evidence) = await checkpoints.ReadVerifiedAsync(scope, checkpointId, predictionAtUtc,
            ReadActivityEvidenceAsync, ct);
        ct.ThrowIfCancellationRequested();
        return ProcessProjectionReducer.Build(prefix, evidence);
    }

    internal static async Task<Dictionary<(string Subject, int Activity), ProcessActivityEvidence>> ReadActivityEvidenceAsync(
        TaskTrackerDbContext source, EventPrefix prefix, CancellationToken ct)
    {
        var taskId = prefix.Checkpoint.Scope.TaskId;
        var events = prefix.Transactions.SelectMany(t => t.Events).ToArray();
        var children = events.Where(e => e.AggregateType == "subtask").Select(e => e.AggregateId).Distinct().ToArray();
        var knownDeletions = events.Where(e => e.EventType == "subtask.activity.TaskDeleted")
            .Select(e => e.AggregateId).Distinct().ToArray();
        if (children.Length > 0 && await source.SubTasks.AnyAsync(s => s.TaskRequestId == taskId &&
                children.Contains(s.Id) && !knownDeletions.Contains(s.Id) && s.DeletedAt != null, ct))
            throw new InvalidOperationException("A subtask in the checkpoint is no longer available in this scope.");

        var result = new Dictionary<(string Subject, int Activity), ProcessActivityEvidence>();
        var taskActivities = ActivityIds(events, "task");
        if (taskActivities.Length > 0)
        {
            var rows = await source.TaskActivities.Where(a => a.TaskRequestId == taskId && taskActivities.Contains(a.Id))
                .Select(a => new ProcessActivityEvidence(a.Id, taskId, a.ActivityType, a.ActorUserId, a.TargetUserId,
                    a.ActorUserId == a.TaskRequest.OwnerId,
                    a.TargetUserId == null ? null : a.TargetUserId == a.TaskRequest.OwnerId,
                    a.SubmissionId, a.Submission == null ? null : a.Submission.RevisionNumber,
                    a.ReviewId, a.Review == null ? null : a.Review.TaskSubmissionId))
                .ToArrayAsync(ct);
            foreach (var row in rows) result.Add(("task", row.ActivityId), row);
        }

        var subtaskActivities = ActivityIds(events, "subtask");
        if (subtaskActivities.Length > 0)
        {
            var rows = await source.SubTaskActivities.Where(a => a.TaskRequestId == taskId && subtaskActivities.Contains(a.Id))
                .Select(a => new ProcessActivityEvidence(a.Id, a.SubTaskId, a.ActivityType, a.ActorUserId, a.TargetUserId,
                    a.ActorUserId == a.TaskRequest.OwnerId,
                    a.TargetUserId == null ? null : a.TargetUserId == a.TaskRequest.OwnerId,
                    a.SubmissionId, a.Submission == null ? null : a.Submission.RevisionNumber,
                    a.ReviewId, a.Review == null ? null : a.Review.SubTaskSubmissionId,
                    a.SubTask.Assignments.Count(p => (p.AssignedAtUtc == null || p.AssignedAtUtc <= a.CreatedAt) &&
                        (p.RemovedAtUtc == null || p.RemovedAtUtc > a.CreatedAt)) > 1))
                .ToArrayAsync(ct);
            foreach (var row in rows) result.Add(("subtask", row.ActivityId), row);
        }
        return result;
    }

    private static int[] ActivityIds(PrefixEvent[] events, string subject) => events
        .Where(e => e.AggregateType == subject && ProcessProjectionReducer.IsWorkflowActivity(e))
        .Select(e => ProcessProjectionReducer.Number(e, "activityId")).OfType<int>().Distinct().ToArray();
}

internal sealed record ProcessActivityEvidence(int ActivityId, int AggregateId,
    Core.Utilities.Enums.TaskActivityType ActivityType, int ActorUserId, int? TargetUserId,
    bool ActorIsOwner, bool? TargetIsOwner,
    int? SubmissionId, int? SubmissionRevision, int? ReviewId, int? ReviewedSubmissionId, bool ConcurrentParticipants = false);
