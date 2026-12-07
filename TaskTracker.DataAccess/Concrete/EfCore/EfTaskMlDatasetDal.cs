using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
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
        var snapshot = await ReadAuthorizedSnapshotAsync(userId, workspaceId, buildAndAudit: null, ct);
        return snapshot.BudgetExceeded ? null : snapshot.Records;
    }

    public Task<TaskMlDatasetAuthorizedSnapshot> GetAuthorizedSnapshotAsync(int userId, int? workspaceId = null,
        CancellationToken ct = default) =>
        ReadAuthorizedSnapshotAsync(userId, workspaceId, buildAndAudit: null, ct);

    public Task<TaskMlDatasetAuthorizedSnapshot> ExecuteLockedExportAsync(int userId, int? workspaceId,
        Func<TaskMlDatasetAuthorizedSnapshot, TaskMlDatasetExportAuditWrite> buildAndAudit,
        CancellationToken ct = default) =>
        ReadAuthorizedSnapshotAsync(userId, workspaceId, buildAndAudit, ct);

    private async Task<TaskMlDatasetAuthorizedSnapshot> ReadAuthorizedSnapshotAsync(int userId, int? workspaceId,
        Func<TaskMlDatasetAuthorizedSnapshot, TaskMlDatasetExportAuditWrite>? buildAndAudit,
        CancellationToken ct)
    {
        try
        {
            return await ReadAuthorizedSnapshotCoreAsync(userId, workspaceId, buildAndAudit, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return new TaskMlDatasetAuthorizedSnapshot
            {
                Records = [],
                ConsentEpochSha256 = ComputeEpochSha256([]),
                SourceHighWatermark = 0,
                LockTimedOut = true
            };
        }
    }

    private async Task<TaskMlDatasetAuthorizedSnapshot> ReadAuthorizedSnapshotCoreAsync(int userId, int? workspaceId,
        Func<TaskMlDatasetAuthorizedSnapshot, TaskMlDatasetExportAuditWrite>? buildAndAudit,
        CancellationToken ct)
    {
        var isNpgsql = context.Database.IsNpgsql();
        await using var transaction = isNpgsql
            ? await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
            : null;

        if (isNpgsql)
            await context.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);

        var candidates = await DirectCsvAuthorizedTasks(userId, workspaceId)
            .OrderBy(x => x.Id)
            .Take(MaxTasks + 1)
            .Select(x => new { x.Id, x.WorkspaceId })
            .ToListAsync(ct);

        if (candidates.Count > MaxTasks)
        {
            if (transaction is not null) await transaction.CommitAsync(ct);
            return new TaskMlDatasetAuthorizedSnapshot
            {
                Records = [],
                ConsentEpochSha256 = ComputeEpochSha256([]),
                SourceHighWatermark = 0,
                BudgetExceeded = true
            };
        }

        var candidateIds = candidates.Select(x => x.Id).ToArray();
        var workspaceIds = candidates.Where(x => x.WorkspaceId.HasValue)
            .Select(x => x.WorkspaceId!.Value)
            .Distinct()
            .OrderBy(x => x)
            .ToArray();

        if (isNpgsql)
        {
            await context.Database.ExecuteSqlRawAsync(
                "SELECT 1 FROM \"Users\" WHERE \"Id\" = @p0 FOR SHARE", [userId], ct);

            if (workspaceIds.Length > 0)
            {
                var wsParam = new NpgsqlParameter("ws", workspaceIds);
                await context.Database.ExecuteSqlRawAsync(
                    "SELECT 1 FROM \"Workspaces\" WHERE \"Id\" = ANY(@ws) ORDER BY \"Id\" FOR SHARE", [wsParam], ct);
            }
            else if (workspaceId.HasValue)
            {
                await context.Database.ExecuteSqlRawAsync(
                    "SELECT 1 FROM \"Workspaces\" WHERE \"Id\" = @p0 FOR SHARE", [workspaceId.Value], ct);
            }

            if (candidateIds.Length > 0)
            {
                var taskParam = new NpgsqlParameter("ids", candidateIds);
                await context.Database.ExecuteSqlRawAsync(
                    "SELECT 1 FROM \"TaskRequests\" WHERE \"Id\" = ANY(@ids) ORDER BY \"Id\" FOR SHARE", [taskParam], ct);

                var subTaskParam = new NpgsqlParameter("ids", candidateIds);
                await context.Database.ExecuteSqlRawAsync(
                    "SELECT 1 FROM \"SubTasks\" WHERE \"TaskRequestId\" = ANY(@ids) ORDER BY \"Id\" FOR SHARE", [subTaskParam], ct);
            }
        }

        var rawTasks = candidateIds.Length == 0
            ? []
            : await DirectCsvAuthorizedTasks(userId, workspaceId)
                .Where(x => candidateIds.Contains(x.Id))
                .OrderBy(x => x.Id)
                .Select(x => new
                {
                    x.Id,
                    x.OwnerId,
                    x.Version,
                    x.Status,
                    x.Activity,
                    x.CreatedAt,
                    x.DeletedAt,
                    x.MlConsentGrantedAt,
                    x.MlConsentPolicyVersion
                })
                .ToListAsync(ct);

        var tasks = new List<dynamic>(rawTasks.Count);
        foreach (var candidate in rawTasks)
        {
            if (await CanonicalConsentEligibility.IsDirectCsvTaskCanonicalEligibleAsync(
                context, candidate.Id, candidate.OwnerId, ct))
            {
                tasks.Add(candidate);
            }
        }

        if (tasks.Count == 0)
        {
            var emptySnapshot = new TaskMlDatasetAuthorizedSnapshot
            {
                Records = [],
                ConsentEpochSha256 = ComputeEpochSha256([]),
                SourceHighWatermark = 0
            };
            if (buildAndAudit is not null)
                await PersistAuditAsync(userId, workspaceId, buildAndAudit(emptySnapshot), ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return emptySnapshot;
        }

        var taskIds = tasks.Select(x => (int)x.Id).ToArray();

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
        {
            if (transaction is not null) await transaction.CommitAsync(ct);
            return new TaskMlDatasetAuthorizedSnapshot
            {
                Records = [],
                ConsentEpochSha256 = ComputeEpochSha256([]),
                SourceHighWatermark = 0,
                BudgetExceeded = true
            };
        }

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

        var highWatermark = await context.AnalyticsOutboxMessages
            .AsNoTracking()
            .Where(o => o.AggregateType == "task" && taskIds.Contains(o.AggregateId))
            .Select(o => (long?)o.SequenceNo)
            .MaxAsync(ct) ?? 0L;

        var hasEpochSchema = await CanonicalConsentEligibility.HasWorkingAccessEpochSchemaAsync(context, ct);
        var epochSignatures = new Dictionary<int, string>();
        if (hasEpochSchema && taskIds.Length > 0)
        {
            var workingEpochs = await context.TaskWorkingAccessEpochs
                .AsNoTracking()
                .Where(e => taskIds.Contains(e.TaskRequestId))
                .OrderBy(e => e.TaskRequestId)
                .ThenBy(e => e.EpochSequence)
                .ThenBy(e => e.Id)
                .Select(e => new { e.TaskRequestId, e.Id, e.EpochSequence, e.AccessEndedAtUtc })
                .ToListAsync(ct);

            var participationEvents = await context.SubTaskParticipationConsentEvents
                .AsNoTracking()
                .Where(e => taskIds.Contains(e.TaskRequestId))
                .OrderBy(e => e.TaskRequestId)
                .ThenBy(e => e.SubTaskAssignmentId)
                .ThenBy(e => e.Id)
                .Select(e => new { e.TaskRequestId, e.Id, e.SubTaskAssignmentId, e.WorkingAccessEpochId, e.Granted, e.PolicyVersion })
                .ToListAsync(ct);

            var workingByTask = workingEpochs.ToLookup(x => x.TaskRequestId);
            var participationByTask = participationEvents.ToLookup(x => x.TaskRequestId);
            foreach (var tid in taskIds)
            {
                var w = string.Join(",", workingByTask[tid].Select(x => $"{x.Id}:{x.EpochSequence}:{(x.AccessEndedAtUtc.HasValue ? 1 : 0)}"));
                var p = string.Join(",", participationByTask[tid].Select(x => $"{x.Id}:{x.SubTaskAssignmentId}:{x.WorkingAccessEpochId}:{(x.Granted ? 1 : 0)}:{x.PolicyVersion}"));
                epochSignatures[tid] = $"w[{w}];p[{p}]";
            }
        }

        var epochEntries = tasks.Select(t => string.Create(CultureInfo.InvariantCulture,
            $"{(int)t.Id}:{(int)t.Version}:{(string?)t.MlConsentPolicyVersion}:{((DateTime?)t.MlConsentGrantedAt)?.Ticks}:{epochSignatures.GetValueOrDefault((int)t.Id)}"));
        var consentEpochSha256 = ComputeEpochSha256(epochEntries);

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

        var records = tasks.Select(task => new TaskMlDatasetSourceRecord
        {
            TaskId = (int)task.Id,
            Status = (TaskTracker.Core.Utilities.Enums.TaskStatus)task.Status,
            Activity = (bool)task.Activity,
            CreatedAt = (DateTime)task.CreatedAt,
            DeletedAt = (DateTime?)task.DeletedAt,
            Snapshot = snapshots.GetValueOrDefault((int)task.Id),
            Activities = activitiesByTask.GetValueOrDefault((int)task.Id) ?? [],
            RevisionProvenance = revisionsByTask.GetValueOrDefault((int)task.Id) ?? []
        }).ToList();

        var result = new TaskMlDatasetAuthorizedSnapshot
        {
            Records = records,
            ConsentEpochSha256 = consentEpochSha256,
            SourceHighWatermark = highWatermark
        };

        if (buildAndAudit is not null)
            await PersistAuditAsync(userId, workspaceId, buildAndAudit(result), ct);

        if (transaction is not null)
            await transaction.CommitAsync(ct);

        return result;
    }

    private async Task PersistAuditAsync(int userId, int? workspaceId, TaskMlDatasetExportAuditWrite audit, CancellationToken ct)
    {
        context.MlDatasetExportAudits.Add(new MlDatasetExportAudit
        {
            Id = audit.ExportId,
            InitiatingUserId = userId,
            WorkspaceId = workspaceId,
            ExportType = audit.ExportType,
            EligibleOnly = audit.EligibleOnly,
            SchemaVersion = audit.SchemaVersion,
            OwnerPolicyVersion = audit.OwnerPolicyVersion,
            CollaborativePolicyVersion = audit.CollaborativePolicyVersion,
            ConsentEpochSha256 = audit.ConsentEpochSha256,
            ContentSha256 = audit.ContentSha256,
            SourceHighWatermark = audit.SourceHighWatermark,
            TotalRowCount = audit.TotalRowCount,
            EligibleRowCount = audit.EligibleRowCount,
            VerificationOutcome = audit.VerificationOutcome,
            CreatedAtUtc = audit.CreatedAtUtc
        });
        await context.SaveChangesAsync(ct);
    }

    private static string ComputeEpochSha256(IEnumerable<string> entries)
    {
        var canonical = string.Join("\n", entries);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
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

    // Used by Direct CSV Export / Eligibility: enforces forward-only unbroken consent epochs (no retroactive grants or post-revocation exports).
    private IQueryable<TaskRequest> DirectCsvAuthorizedTasks(int userId, int? workspaceId)
    {
        var tasks = AuthorizedTasks(userId, workspaceId).Where(x =>
            (context.TaskMlConsentEvents.Any(e => e.TaskRequestId == x.Id)
                ? context.TaskMlConsentEvents.Any(e => e.TaskRequestId == x.Id && e.Granted) &&
                  !context.TaskMlConsentEvents.Any(e => e.TaskRequestId == x.Id && !e.Granted) &&
                  !context.TaskMlConsentEvents.Any(e => e.TaskRequestId == x.Id && e.Granted && e.OccurredAtUtc > x.CreatedAt)
                : x.MlConsentGrantedAt <= x.CreatedAt.AddSeconds(1)) &&
            !context.AnalyticsOutboxMessages.Any(o => o.AggregateType == "task" && o.AggregateId == x.Id &&
                o.EventType == "task.consent_scope.invalidated"));

        var collabEvents = context.TaskCollaborativeMlConsentEvents;
        var contributors = ContributorPairs();
        return tasks.Where(t => !contributors.Any(c => c.TaskRequestId == t.Id && c.UserId != null && c.UserId != t.OwnerId &&
            (collabEvents.Any(revoked => revoked.TaskRequestId == t.Id && !revoked.Granted &&
                (revoked.ActorUserId == t.OwnerId || revoked.ActorUserId == c.UserId)) ||
             context.TaskActivities.Any(a => a.TaskRequestId == t.Id &&
                a.ActivityType == TaskActivityType.ParticipantRemoved &&
                a.TargetUserId == c.UserId))));
    }

    public IQueryable<TaskRequest> ConsentedTasks(int? taskId = null, int[]? eventParticipants = null)
    {
        var tasks = context.TaskRequests.AsNoTracking().Where(x => x.Activity && x.MlConsentGranted &&
            x.MlConsentGrantedAt != null && x.MlConsentRevokedAt == null &&
            x.MlConsentPolicyVersion == TaskMlConsentEvent.CurrentPolicyVersion &&
            // Owner consent must belong to the owner's current workspace membership epoch (G4-F04).
            (x.WorkspaceId == null || x.Workspace!.Members.Any(m => m.UserId == x.OwnerId && m.IsActive &&
                x.MlConsentGrantedAt >= m.JoinedAt)));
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
            .Concat(context.SubTaskAssignments.Select(a =>
                new TaskContributorPair { TaskRequestId = a.SubTask.TaskRequestId, UserId = a.UserId }))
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
