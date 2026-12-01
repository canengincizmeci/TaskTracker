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
        var query = AuthorizedTasks(userId, workspaceId);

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

    // Consent is shared by the API export and the worker. Caller access is a separate filter in the API.
    public IQueryable<TaskRequest> AuthorizedTasks(int userId, int? workspaceId)
    {
        var tasks = ConsentedTasks();
        return workspaceId.HasValue
            ? tasks.Where(x => x.WorkspaceId == workspaceId.Value &&
                x.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive))
            : tasks.Where(x =>
                (x.WorkspaceId == null && (x.OwnerId == userId ||
                    x.TaskShares.Any(s => s.SharedWithUserId == userId &&
                        s.Permission >= TaskPermission.View && s.Permission <= TaskPermission.Manage))) ||
                (x.WorkspaceId != null &&
                    x.Workspace!.Members.Any(m => m.UserId == userId && m.IsActive)));
    }

    public IQueryable<TaskRequest> ConsentedTasks(int? taskId = null, int[]? eventParticipants = null)
    {
        var tasks = context.TaskRequests.AsNoTracking().Where(x => x.Activity && x.MlConsentGranted &&
            x.MlConsentGrantedAt != null && x.MlConsentRevokedAt == null &&
            x.MlConsentPolicyVersion == TaskMlConsentEvent.CurrentPolicyVersion &&
            (x.WorkspaceId == null || x.Workspace!.Members.Any(m => m.UserId == x.OwnerId && m.IsActive)));
        if (taskId.HasValue)
            tasks = tasks.Where(x => x.Id == taskId.Value);
        return RequireCollaborativeConsent(tasks, taskId, eventParticipants);
    }

    public Task<bool> HasValidDelegatedSnapshotAuditAsync(int taskId, CancellationToken ct = default) =>
        context.TaskRequests.AsNoTracking().AnyAsync(t => t.Id == taskId &&
            !context.TaskPlanningSnapshots.Any(s => s.TaskRequestId == t.Id &&
                s.InitialAssignmentState == TaskInitialAssignmentState.Delegated &&
                !context.TaskActivities.Any(a => a.TaskRequestId == t.Id &&
                    a.ActivityType == TaskActivityType.UserAssigned &&
                    a.ActorUserId == t.OwnerId && a.CreatedAt == s.CreatedAtUtc &&
                    a.TargetUserId != null && a.TargetUserId != t.OwnerId)), ct);

    public IQueryable<int> GetTaskContributors(int taskId, int ownerId) =>
        ContributorPairs()
            .Where(c => c.TaskRequestId == taskId && c.UserId != null && c.UserId != ownerId)
            .Select(c => c.UserId!.Value)
            .Distinct();

    private IQueryable<TaskContributorPair> ContributorPairs() =>
        // Keep historical and soft-deleted contributions in scope. Invitations and access alone are not contributions.
        context.TaskRequests.Where(t => t.AssigneeUserId != null)
            .Select(t => new TaskContributorPair { TaskRequestId = t.Id, UserId = t.AssigneeUserId })
            .Concat(context.TaskPlanningRevisions.Select(r => new TaskContributorPair { TaskRequestId = r.TaskRequestId, UserId = r.ChangedByUserId }))
            .Concat(context.TaskActivities.Where(a => a.ActivityType != TaskActivityType.UserInvited &&
                    a.ActivityType != TaskActivityType.InvitationAccepted &&
                    a.ActivityType != TaskActivityType.InvitationRejected &&
                    a.ActivityType != TaskActivityType.InvitationCancelled &&
                    (a.ToStatus != null || a.ActivityType == TaskActivityType.TaskCreated ||
                    a.ActivityType == TaskActivityType.TaskReopened || a.ActivityType == TaskActivityType.TaskCancelled ||
                    a.ActivityType == TaskActivityType.TaskDeleted || a.ActivityType == TaskActivityType.TaskDetailsUpdated ||
                    a.ActivityType == TaskActivityType.UserAssigned || a.ActivityType == TaskActivityType.UserUnassigned))
                .Select(a => new TaskContributorPair { TaskRequestId = a.TaskRequestId, UserId = a.ActorUserId }))
            .Concat(context.TaskActivities.Where(a => a.ActivityType == TaskActivityType.UserAssigned ||
                    a.ActivityType == TaskActivityType.UserUnassigned)
                .Select(a => new TaskContributorPair { TaskRequestId = a.TaskRequestId, UserId = a.TargetUserId }))
            .Concat(context.TaskMessages.Select(m => new TaskContributorPair { TaskRequestId = m.TaskRequestId, UserId = m.SenderUserId }))
            .Concat(context.TaskAttachments.Select(f => new TaskContributorPair { TaskRequestId = f.TaskRequestId, UserId = f.UploaderUserId }))
            .Concat(context.TaskSubmissions.Select(s => new TaskContributorPair { TaskRequestId = s.TaskRequestId, UserId = s.SubmittedByUserId }))
            .Concat(context.TaskSubmissionReviews.Select(r => new TaskContributorPair { TaskRequestId = r.TaskSubmission.TaskRequestId, UserId = r.ReviewerUserId }))
            .Concat(context.SubTasks.Select(s => new TaskContributorPair { TaskRequestId = s.TaskRequestId, UserId = s.CreatedByUserId }))
            .Concat(context.SubTasks.Select(s => new TaskContributorPair { TaskRequestId = s.TaskRequestId, UserId = s.AssigneeUserId }))
            .Concat(context.SubTaskActivities.Select(a => new TaskContributorPair { TaskRequestId = a.TaskRequestId, UserId = a.ActorUserId }))
            .Concat(context.SubTaskActivities.Where(a => a.ActivityType == TaskActivityType.UserAssigned ||
                    a.ActivityType == TaskActivityType.UserUnassigned)
                .Select(a => new TaskContributorPair { TaskRequestId = a.TaskRequestId, UserId = a.TargetUserId }))
            .Concat(context.SubTaskSubmissions.Select(s => new TaskContributorPair { TaskRequestId = s.TaskRequestId, UserId = s.SubmittedByUserId }))
            .Concat(context.SubTaskSubmissionReviews.Select(r => new TaskContributorPair { TaskRequestId = r.SubTaskSubmission.TaskRequestId, UserId = r.ReviewerUserId }))
            .Concat(context.SubTaskPlanningSnapshots.Select(s =>
                new TaskContributorPair { TaskRequestId = s.SubTask.TaskRequestId, UserId = s.CreatedByUserId }))
            .Concat(context.SubTaskPlanningSnapshots.Select(s =>
                new TaskContributorPair { TaskRequestId = s.SubTask.TaskRequestId, UserId = s.InitialPlan.AssigneeUserId }))
            .Concat(context.SubTaskPlanningRevisions.Select(r => new TaskContributorPair { TaskRequestId = r.SubTask.TaskRequestId, UserId = r.ChangedByUserId }))
            .Concat(context.SubTaskPlanningRevisions.Select(r => new TaskContributorPair { TaskRequestId = r.SubTask.TaskRequestId, UserId = r.Before.AssigneeUserId }))
            .Concat(context.SubTaskPlanningRevisions.Select(r => new TaskContributorPair { TaskRequestId = r.SubTask.TaskRequestId, UserId = r.After.AssigneeUserId }));

    private sealed class TaskContributorPair
    {
        public int TaskRequestId { get; init; }
        public int? UserId { get; init; }
    }

    private IQueryable<TaskRequest> RequireCollaborativeConsent(IQueryable<TaskRequest> tasks,
        int? taskId, int[]? eventParticipants)
    {
        var events = context.TaskCollaborativeMlConsentEvents;
        var grants = events.Where(e => e.Granted && e.PolicyVersion == TaskCollaborativeMlConsentEvent.CurrentPolicyVersion &&
            !events.Any(later => later.TaskRequestId == e.TaskRequestId && later.ActorUserId == e.ActorUserId && later.Id > e.Id));

        var contributors = ContributorPairs();

        if (taskId.HasValue && eventParticipants is { Length: > 0 })
            contributors = contributors.Concat(context.Users.Where(u => eventParticipants.Contains(u.Id))
                .Select(u => new TaskContributorPair { TaskRequestId = taskId.Value, UserId = u.Id }));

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
