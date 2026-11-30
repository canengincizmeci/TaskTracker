using System.Data;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Abstract;

namespace TaskTracker.DataAccess.Concrete.EfCore;

public class EfTaskMlDatasetDal(TaskTrackerDbContext context) : ITaskMlDatasetDal
{
    public const int MaxTasks = 5_000;
    public const int MaxHistoryRecords = 50_000;

    public async Task<List<TaskMlDatasetSourceRecord>?> GetAuthorizedRecordsAsync(int userId, int? workspaceId = null,
        CancellationToken ct = default)
    {
        // The consent and contribution checks must see the same snapshot as the features and labels.
        await using var snapshotTransaction = context.Database.IsNpgsql()
            ? await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
            : null;
        var query = context.TaskRequests.AsNoTracking().Where(x => x.Activity && x.MlConsentGranted &&
            x.MlConsentGrantedAt != null && x.MlConsentRevokedAt == null &&
            x.MlConsentPolicyVersion == TaskMlConsentEvent.CurrentPolicyVersion &&
            (x.WorkspaceId == null || x.Workspace!.Members.Any(m => m.UserId == x.OwnerId && m.IsActive)));

        query = workspaceId.HasValue
            ? query.Where(x => x.WorkspaceId == workspaceId.Value &&
                x.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive))
            : query.Where(x =>
                (x.WorkspaceId == null && (x.OwnerId == userId ||
                    x.TaskShares.Any(s => s.SharedWithUserId == userId &&
                        s.Permission >= TaskPermission.View && s.Permission <= TaskPermission.Manage))) ||
                (x.WorkspaceId != null &&
                    x.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive)));

        query = RequireCollaborativeConsent(query);

        var tasks = await query
            .OrderBy(x => x.Id)
            .Take(MaxTasks + 1)
            .Select(x => new
            {
                x.Id,
                x.Status,
                x.Activity,
                x.CreatedAt,
                x.DeletedAt
            })
            .ToListAsync(ct);

        if (tasks.Count == 0)
            return [];
        if (tasks.Count > MaxTasks)
            return null;

        var taskIds = tasks.Select(x => x.Id).ToArray();

        var snapshots = await context.TaskPlanningSnapshots
            .AsNoTracking()
            .Where(x => taskIds.Contains(x.TaskRequestId))
            .ToDictionaryAsync(x => x.TaskRequestId, ct);

        var activities = await context.TaskActivities
            .AsNoTracking()
            .Where(x => taskIds.Contains(x.TaskRequestId) && (x.ToStatus != null ||
                x.ActivityType == TaskActivityType.TaskCreated || x.ActivityType == TaskActivityType.TaskReopened ||
                x.ActivityType == TaskActivityType.TaskCancelled || x.ActivityType == TaskActivityType.TaskDeleted))
            .OrderBy(x => x.TaskRequestId)
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Take(MaxHistoryRecords + 1)
            .Select(x => new TaskActivity
            {
                Id = x.Id,
                TaskRequestId = x.TaskRequestId,
                CreatedAt = x.CreatedAt,
                ActivityType = x.ActivityType,
                ToStatus = x.ToStatus
            })
            .ToListAsync(ct);

        if (activities.Count > MaxHistoryRecords)
            return null;

        var revisions = await context.TaskPlanningRevisions
            .AsNoTracking()
            .Where(x => taskIds.Contains(x.TaskRequestId) && x.RevisionNumber == 1)
            .Select(x => new
            {
                x.TaskRequestId,
                x.RevisionNumber,
                x.ChangedAt
            })
            .ToListAsync(ct);

        if (snapshotTransaction is not null)
            await snapshotTransaction.CommitAsync(ct);

        var activitiesByTask = activities
            .GroupBy(x => x.TaskRequestId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<TaskActivity>)g.ToList());

        var revisionsByTask = revisions
            .GroupBy(x => x.TaskRequestId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<TaskPlanningRevisionProvenance>)g.Select(r =>
                new TaskPlanningRevisionProvenance
                {
                    RevisionNumber = r.RevisionNumber,
                    ChangedAt = r.ChangedAt
                }).ToList());

        return tasks.Select(task => new TaskMlDatasetSourceRecord
        {
            TaskId = task.Id,
            Status = task.Status,
            Activity = task.Activity,
            CreatedAt = task.CreatedAt,
            DeletedAt = task.DeletedAt,
            Snapshot = snapshots.GetValueOrDefault(task.Id),
            Activities = activitiesByTask.GetValueOrDefault(task.Id) ?? [],
            RevisionProvenance = revisionsByTask.GetValueOrDefault(task.Id) ?? []
        }).ToList();
    }

    private IQueryable<TaskRequest> RequireCollaborativeConsent(IQueryable<TaskRequest> tasks)
    {
        var events = context.TaskCollaborativeMlConsentEvents;
        var grants = events.Where(e => e.Granted && e.PolicyVersion == TaskCollaborativeMlConsentEvent.CurrentPolicyVersion &&
            !events.Any(later => later.TaskRequestId == e.TaskRequestId && later.ActorUserId == e.ActorUserId && later.Id > e.Id));

        // Keep historical and soft-deleted contributions in scope. Access alone is not a contribution.
        var contributors = context.TaskRequests.Where(t => t.AssigneeUserId != null)
            .Select(t => new { TaskRequestId = t.Id, UserId = t.AssigneeUserId })
            .Concat(context.TaskPlanningRevisions.Select(r => new { r.TaskRequestId, UserId = (int?)r.ChangedByUserId }))
            .Concat(context.TaskActivities.Where(a => a.ToStatus != null || a.ActivityType == TaskActivityType.TaskCreated ||
                    a.ActivityType == TaskActivityType.TaskReopened || a.ActivityType == TaskActivityType.TaskCancelled ||
                    a.ActivityType == TaskActivityType.TaskDeleted || a.ActivityType == TaskActivityType.TaskDetailsUpdated)
                .Select(a => new { a.TaskRequestId, UserId = (int?)a.ActorUserId }))
            .Concat(context.TaskActivities.Where(a => a.ActivityType == TaskActivityType.UserAssigned ||
                    a.ActivityType == TaskActivityType.UserUnassigned)
                .Select(a => new { a.TaskRequestId, UserId = a.TargetUserId }))
            .Concat(context.TaskMessages.Select(m => new { m.TaskRequestId, UserId = (int?)m.SenderUserId }))
            .Concat(context.TaskAttachments.Select(f => new { f.TaskRequestId, UserId = (int?)f.UploaderUserId }))
            .Concat(context.TaskSubmissions.Select(s => new { s.TaskRequestId, UserId = (int?)s.SubmittedByUserId }))
            .Concat(context.TaskSubmissionReviews.Select(r => new { r.TaskSubmission.TaskRequestId, UserId = (int?)r.ReviewerUserId }))
            .Concat(context.SubTasks.Select(s => new { s.TaskRequestId, UserId = (int?)s.CreatedByUserId }))
            .Concat(context.SubTasks.Select(s => new { s.TaskRequestId, UserId = s.AssigneeUserId }))
            .Concat(context.SubTaskActivities.Select(a => new { a.TaskRequestId, UserId = (int?)a.ActorUserId }))
            .Concat(context.SubTaskActivities.Where(a => a.ActivityType == TaskActivityType.UserAssigned ||
                    a.ActivityType == TaskActivityType.UserUnassigned)
                .Select(a => new { a.TaskRequestId, UserId = a.TargetUserId }))
            .Concat(context.SubTaskSubmissions.Select(s => new { s.TaskRequestId, UserId = (int?)s.SubmittedByUserId }))
            .Concat(context.SubTaskSubmissionReviews.Select(r => new { r.SubTaskSubmission.TaskRequestId, UserId = (int?)r.ReviewerUserId }))
            .Concat(context.SubTaskPlanningSnapshots.Select(s =>
                new { s.SubTask.TaskRequestId, UserId = (int?)s.CreatedByUserId }))
            .Concat(context.SubTaskPlanningSnapshots.Select(s =>
                new { s.SubTask.TaskRequestId, UserId = s.InitialPlan.AssigneeUserId }))
            .Concat(context.SubTaskPlanningRevisions.Select(r => new { r.SubTask.TaskRequestId, UserId = (int?)r.ChangedByUserId }))
            .Concat(context.SubTaskPlanningRevisions.Select(r => new { r.SubTask.TaskRequestId, UserId = r.Before.AssigneeUserId }))
            .Concat(context.SubTaskPlanningRevisions.Select(r => new { r.SubTask.TaskRequestId, UserId = r.After.AssigneeUserId }));

        // The snapshot stores the initial assignment state without an identity. Require the matching creation audit.
        return tasks.Where(t => !context.TaskPlanningSnapshots.Any(s => s.TaskRequestId == t.Id &&
                s.InitialAssignmentState == TaskInitialAssignmentState.Delegated &&
                !context.TaskActivities.Any(a => a.TaskRequestId == t.Id && a.ActivityType == TaskActivityType.UserAssigned &&
                    a.ActorUserId == t.OwnerId && a.CreatedAt == s.CreatedAtUtc &&
                    a.TargetUserId != null && a.TargetUserId != t.OwnerId)) &&
            !contributors.Any(c => c.TaskRequestId == t.Id && c.UserId != null && c.UserId != t.OwnerId &&
                (!grants.Any(g => g.TaskRequestId == t.Id && g.ActorUserId == t.OwnerId &&
                    (t.WorkspaceId == null ? g.AccessStartedAtUtc == t.CreatedAt : t.Workspace!.Members.Any(m =>
                        m.UserId == g.ActorUserId && m.IsActive && g.AccessStartedAtUtc == m.JoinedAt))) ||
                 !grants.Any(g => g.TaskRequestId == t.Id && g.ActorUserId == c.UserId &&
                    (t.WorkspaceId == null ? t.TaskShares.Any(s => s.SharedWithUserId == g.ActorUserId &&
                        s.Permission >= TaskPermission.View && s.Permission <= TaskPermission.Manage &&
                        g.AccessStartedAtUtc == (s.SharedAt ?? t.CreatedAt)) : t.Workspace!.Members.Any(m =>
                            m.UserId == g.ActorUserId && m.IsActive && g.AccessStartedAtUtc == m.JoinedAt))))));
    }

    public Task<TaskPlanningSnapshot?> GetSnapshotAsync(int taskId, CancellationToken ct = default) =>
        context.TaskPlanningSnapshots
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TaskRequestId == taskId, ct);
}
