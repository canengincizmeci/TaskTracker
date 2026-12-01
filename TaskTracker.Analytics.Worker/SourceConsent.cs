using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;

namespace TaskTracker.Analytics.Worker;

public enum ConsentVerdict
{
    Authorized,
    SuppressEventOnly,
    AwaitingConsent,
    InvalidateTask
}

public sealed record ConsentEvaluation(ConsentVerdict Verdict, long ObservedTransitions = 0);

public sealed class SourceConsent(WorkerConnections connections, IOptions<WorkerOptions>? settings = null)
{
    private readonly WorkerOptions options = settings?.Value ?? new();

    private static readonly string[] TaskEpochResetTypes =
    [
        ClaimedEvent.OwnerRevoked,
        ClaimedEvent.CollaborativeRevoked,
        ClaimedEvent.ScopeInvalidated,
        ClaimedEvent.TaskDeleted
    ];

    public async Task<bool> CanDeliverAsync(SafeEvent item, CancellationToken ct) =>
        (await EvaluateAsync(item, ct)).Verdict == ConsentVerdict.Authorized;

    public async Task<ConsentEvaluation> EvaluateAsync(SafeEvent item, CancellationToken ct) =>
        (await EvaluateBatchAsync([item], ct))[0];

    internal async Task<ConsentEvaluation[]> EvaluateBatchAsync(IReadOnlyList<SafeEvent> items, CancellationToken ct)
    {
        await using var context = CreateContext();
        await using var snapshot = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var results = await EvaluateBatchAsync(context, items, ct);
        await snapshot.CommitAsync(ct);
        return results;
    }

    internal async Task<ConsentEvaluation[]> EvaluateBatchAsync(TaskTrackerDbContext context,
        IReadOnlyList<SafeEvent> items, CancellationToken ct, bool prefetchParticipants = false)
    {
        var taskId = items[0].TaskId;
        var task = await context.TaskRequests.SingleOrDefaultAsync(x => x.Id == taskId, ct)
            ?? throw new InvalidAnalyticsEventException("missing_provenance");
        var dal = new EfTaskMlDatasetDal(context);
        var taskEligible = task.Activity && !task.DeletedAt.HasValue && task.MlConsentGranted &&
            task.MlConsentGrantedAt.HasValue && !task.MlConsentRevokedAt.HasValue &&
            task.MlConsentPolicyVersion == TaskMlConsentEvent.CurrentPolicyVersion &&
            (task.WorkspaceId is not int workspaceId || await context.WorkspaceMembers
                .AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == task.OwnerId && m.IsActive, ct)) &&
            await dal.HasValidDelegatedSnapshotAuditAsync(taskId, ct);

        var contributorIds = taskEligible ? await dal.GetTaskContributors(taskId, task.OwnerId).ToArrayAsync(ct) : [];
        var accessMap = taskEligible ? await ReadActiveAccessMapAsync(context, task, ct) : [];
        var history = taskEligible ? await context.TaskCollaborativeMlConsentEvents
            .Where(x => x.TaskRequestId == taskId).OrderBy(x => x.Id).ToListAsync(ct) : [];
        var latestByUser = history.GroupBy(x => x.ActorUserId).ToDictionary(g => g.Key, g => g.Last());

        Task<ConsentEpoch>? epoch = null;
        Task<ConsentEpoch> ReadEpoch() =>
            epoch ??= ReadEpochAsync(context, task, contributorIds, accessMap, history, ct);

        // Checkpoints can contain thousands of events. Fetch provenance once per source table.
        var participants = prefetchParticipants ? await CheckpointParticipants.ReadAsync(context, taskId, items, ct) : null;
        var results = new ConsentEvaluation[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var people = participants is null ? await ReadParticipantsAsync(context, items[i], ct) : participants[i];
            if (people is null) throw new InvalidAnalyticsEventException("missing_provenance");
            results[i] = new(taskEligible
                ? await EvaluateItemAsync(context, task, items[i], people, contributorIds, accessMap, latestByUser, ReadEpoch, ct)
                : ConsentVerdict.InvalidateTask);
        }

        if (results.Any(x => x.Verdict == ConsentVerdict.AwaitingConsent))
        {
            var transitions = await context.AnalyticsOutboxMessages.LongCountAsync(x =>
                x.AggregateType == "task" && x.AggregateId == taskId && OutboxStore.ConsentWakeTypes.Contains(x.EventType), ct);
            for (var i = 0; i < results.Length; i++)
                if (results[i].Verdict == ConsentVerdict.AwaitingConsent)
                    results[i] = results[i] with { ObservedTransitions = transitions };
        }
        return results;
    }

    private async Task<ConsentVerdict> EvaluateItemAsync(TaskTrackerDbContext context, TaskRequest task, SafeEvent item,
        int?[] people, int[] contributorIds, Dictionary<int, DateTime> accessMap,
        Dictionary<int, TaskCollaborativeMlConsentEvent> latestCollaborativeByUser,
        Func<Task<ConsentEpoch>> readEpoch, CancellationToken ct)
    {
        var eventUserIds = people.OfType<int>().Distinct().ToArray();
        var nowUtc = DateTime.UtcNow;
        var retentionExpired = nowUtc >= item.Envelope.OccurredAtUtc.Add(options.ConsentRetentionWindow);

        if (contributorIds.Length > 0)
        {
            var requiredTaskUsers = new int[contributorIds.Length + 1];
            requiredTaskUsers[0] = task.OwnerId;
            contributorIds.CopyTo(requiredTaskUsers, 1);

            var allGranted = true;
            foreach (var userId in requiredTaskUsers)
            {
                if (!accessMap.TryGetValue(userId, out var accessSince))
                {
                    return ConsentVerdict.InvalidateTask;
                }

                latestCollaborativeByUser.TryGetValue(userId, out var latest);
                if (IsCollaborativeGrantActive(latest, accessSince))
                    continue;

                // Explicit refusal for the current access epoch invalidates collaborative eligibility immediately.
                if (latest is { Granted: false } && SameMicroseconds(latest.AccessStartedAtUtc, accessSince))
                {
                    return ConsentVerdict.InvalidateTask;
                }

                allGranted = false;
            }

            if (!allGranted)
            {
                return retentionExpired ? ConsentVerdict.InvalidateTask : ConsentVerdict.AwaitingConsent;
            }
        }

        // 3. Task-wide consent is currently valid. Check event-specific non-contributor participants (e.g. invitations).
        var extraEventUsers = eventUserIds
            .Where(u => u != task.OwnerId && !contributorIds.Contains(u))
            .ToArray();

        if (extraEventUsers.Length > 0)
        {
            var requiredEventUsers = new int[extraEventUsers.Length + 1];
            requiredEventUsers[0] = task.OwnerId;
            extraEventUsers.CopyTo(requiredEventUsers, 1);

            var allEventUsersGranted = requiredEventUsers.All(u =>
                accessMap.TryGetValue(u, out var accessSince) &&
                latestCollaborativeByUser.TryGetValue(u, out var latest) &&
                IsCollaborativeGrantActive(latest, accessSince));

            if (!allEventUsersGranted)
            {
                var canStillComplete = !retentionExpired &&
                    item.Envelope.EventType is not (ClaimedEvent.InvitationRejected or
                        ClaimedEvent.InvitationCancelled or ClaimedEvent.ParticipantRemoved) &&
                    await CanEventUsersStillGrantAsync(context, task, requiredEventUsers, accessMap,
                        latestCollaborativeByUser, nowUtc, ct);

                // Never wipe valid task history when a non-contributing invitee declines or an invitation is cancelled.
                return canStillComplete ? ConsentVerdict.AwaitingConsent : ConsentVerdict.SuppressEventOnly;
            }
        }

        // 4. Epoch & ABA race protection: never deliver an event from before a revocation or from a revoked window.
        if ((await readEpoch()).Excludes(item.Envelope))
        {
            return ConsentVerdict.SuppressEventOnly;
        }

        return ConsentVerdict.Authorized;
    }

    public async Task VerifyRevocationAsync(SafeEvent item, CancellationToken ct)
    {
        await using var context = CreateContext();
        var scope = await ReadParticipantsAsync(context, item, ct);
        if (scope is null) throw new InvalidAnalyticsEventException("missing_revocation_provenance");
    }

    public async Task<bool> IsContributorRemovalAsync(SafeEvent item, CancellationToken ct)
    {
        await using var context = CreateContext();
        var removal = await context.TaskActivities
            .Where(a => a.Id == item.SourceId && a.TaskRequestId == item.TaskId &&
                a.ActivityType == TaskActivityType.ParticipantRemoved)
            .Select(a => new { a.TargetUserId, a.TaskRequest.OwnerId }).SingleOrDefaultAsync(ct);
        if (removal?.TargetUserId is not int userId)
            throw new InvalidAnalyticsEventException("missing_revocation_provenance");
        return await new EfTaskMlDatasetDal(context).GetTaskContributors(item.TaskId, removal.OwnerId).ContainsAsync(userId, ct);
    }

    private static async Task<Dictionary<int, DateTime>> ReadActiveAccessMapAsync(TaskTrackerDbContext context,
        TaskRequest task, CancellationToken ct)
    {
        if (task.WorkspaceId is int workspaceId)
        {
            return await context.WorkspaceMembers
                .Where(m => m.WorkspaceId == workspaceId && m.IsActive)
                .ToDictionaryAsync(m => m.UserId, m => m.JoinedAt, ct);
        }

        var map = new Dictionary<int, DateTime> { [task.OwnerId] = task.CreatedAt };
        var shares = await context.TaskShares
            .Where(s => s.TaskRequestId == task.Id &&
                s.Permission >= TaskPermission.View && s.Permission <= TaskPermission.Manage)
            .ToListAsync(ct);
        foreach (var share in shares)
            map[share.SharedWithUserId] = share.SharedAt ?? task.CreatedAt;
        return map;
    }

    private static async Task<bool> CanEventUsersStillGrantAsync(TaskTrackerDbContext context, TaskRequest task,
        int[] requiredUsers, Dictionary<int, DateTime> accessMap,
        Dictionary<int, TaskCollaborativeMlConsentEvent> latestByUser, DateTime nowUtc, CancellationToken ct)
    {
        foreach (var userId in requiredUsers)
        {
            if (accessMap.TryGetValue(userId, out var accessSince))
            {
                if (latestByUser.TryGetValue(userId, out var latest) && !latest.Granted &&
                    SameMicroseconds(latest.AccessStartedAtUtc, accessSince))
                    return false;
                continue;
            }

            if (task.WorkspaceId.HasValue)
                return false;

            var hasPendingInvitation = await context.TaskShareInvitations.AnyAsync(i =>
                i.TaskRequestId == task.Id && i.InvitedUserId == userId &&
                i.Status == TaskShareInvitationStatus.Pending &&
                (i.ExpiresAt == null || i.ExpiresAt > nowUtc), ct);
            if (!hasPendingInvitation)
                return false;
        }
        return true;
    }

    private sealed record ConsentEpoch(long MinimumSequence, long MinimumOccurredUs, long OwnerGrantSequence,
        Guid? InitialGrantCorrelation, bool MissingRestoringGrant)
    {
        public bool Excludes(ClaimedEvent item) => MissingRestoringGrant || item.SequenceNo < MinimumSequence ||
            Microseconds(item.OccurredAtUtc) < MinimumOccurredUs ||
            (item.SequenceNo < OwnerGrantSequence && item.CorrelationId != InitialGrantCorrelation);
    }

    private static async Task<ConsentEpoch> ReadEpochAsync(TaskTrackerDbContext context, TaskRequest task,
        int[] contributorIds, Dictionary<int, DateTime> accessMap,
        List<TaskCollaborativeMlConsentEvent> collaborativeHistory, CancellationToken ct)
    {
        var minimumOccurred = Microseconds(task.MlConsentGrantedAt!.Value);
        var transitions = await context.AnalyticsOutboxMessages
            .Where(o => o.AggregateType == "task" && o.AggregateId == task.Id &&
                (TaskEpochResetTypes.Contains(o.EventType) || o.EventType == ClaimedEvent.OwnerGranted ||
                    o.EventType == ClaimedEvent.CollaborativeGranted))
            .Select(o => new { o.SourceKey, o.EventType, o.SequenceNo, o.CorrelationId }).ToListAsync(ct);
        var minimumSequence = transitions.Where(x => TaskEpochResetTypes.Contains(x.EventType))
            .Select(x => x.SequenceNo).DefaultIfEmpty().Max();
        var latestOwnerGrant = await context.TaskMlConsentEvents
            .Where(e => e.TaskRequestId == task.Id && e.Granted)
            .OrderByDescending(e => e.Id)
            .Select(e => new { e.Id, IsInitial = !context.TaskMlConsentEvents.Any(prior =>
                prior.TaskRequestId == e.TaskRequestId && prior.Id < e.Id) })
            .FirstOrDefaultAsync(ct);
        var ownerKey = latestOwnerGrant?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var ownerGrantOutbox = transitions.SingleOrDefault(o => o.EventType == ClaimedEvent.OwnerGranted && o.SourceKey == ownerKey);

        // An access change ends the previous epoch even if first observed after the member rejoins.
        var memberRemovals = task.WorkspaceId is null ? [] : await (
            from o in context.AnalyticsOutboxMessages
            from m in context.WorkspaceMembers
            where o.AggregateType == "task" && o.AggregateId == task.Id &&
                  o.EventType == ClaimedEvent.ScopeInvalidated && m.WorkspaceId == task.WorkspaceId &&
                  o.SourceKey.StartsWith(m.Id.ToString() + ":")
            select new { m.UserId, o.SequenceNo, o.OccurredAtUtc }).ToListAsync(ct);
        var participantRemovals = contributorIds.Length == 0 ? [] : await (
            from o in context.AnalyticsOutboxMessages
            join a in context.TaskActivities on o.AggregateId equals a.TaskRequestId
            where o.AggregateType == "task" && o.AggregateId == task.Id &&
                  o.EventType == ClaimedEvent.ParticipantRemoved &&
                  o.SourceKey == a.Id.ToString() && a.TargetUserId != null && contributorIds.Contains(a.TargetUserId.Value)
            select new { UserId = a.TargetUserId!.Value, o.SequenceNo, o.OccurredAtUtc }).ToListAsync(ct);
        var missingRestoringGrant = false;
        foreach (var removal in memberRemovals.Concat(participantRemovals).GroupBy(r => r.UserId)
                     .Select(g => g.MaxBy(r => r.SequenceNo)!))
        {
            minimumSequence = Math.Max(minimumSequence, removal.SequenceNo + 1);
            minimumOccurred = Math.Max(minimumOccurred, Microseconds(removal.OccurredAtUtc) + 1);
            if (!accessMap.TryGetValue(removal.UserId, out var accessSince))
                continue;
            minimumOccurred = Math.Max(minimumOccurred, Microseconds(accessSince));

            if (contributorIds.Length > 0 &&
                (removal.UserId == task.OwnerId || contributorIds.Contains(removal.UserId)))
            {
                var restoringGrant = collaborativeHistory.FirstOrDefault(e => e.ActorUserId == removal.UserId &&
                    IsCollaborativeGrantActive(e, accessSince) &&
                    Microseconds(e.OccurredAtUtc) >= Microseconds(accessSince));
                if (restoringGrant is null)
                    missingRestoringGrant = true;
                else
                    minimumOccurred = Math.Max(minimumOccurred, Microseconds(restoringGrant.OccurredAtUtc));
            }
        }

        // 4c. Collaborative revoked-window check: if a participant previously revoked (Granted = false) and later re-granted,
        // events recorded during the revoked gap (before the restoring grant) remain excluded.
        foreach (var group in collaborativeHistory.GroupBy(x => x.ActorUserId))
        {
            var hasPriorRevocation = false;
            TaskCollaborativeMlConsentEvent? restoringGrant = null;
            foreach (var decision in group)
            {
                if (!decision.Granted)
                {
                    hasPriorRevocation = true;
                    restoringGrant = null;
                }
                else if (hasPriorRevocation && restoringGrant is null)
                {
                    restoringGrant = decision;
                }
            }

            if (hasPriorRevocation && restoringGrant is not null)
            {
                minimumOccurred = Math.Max(minimumOccurred, Microseconds(restoringGrant.OccurredAtUtc));
                var restoreKey = restoringGrant.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var restoreSequence = transitions.SingleOrDefault(o =>
                    o.EventType == ClaimedEvent.CollaborativeGranted && o.SourceKey == restoreKey)?.SequenceNo ?? 0;
                minimumSequence = Math.Max(minimumSequence, restoreSequence);
            }
        }

        return new(minimumSequence, minimumOccurred, ownerGrantOutbox?.SequenceNo ?? 0,
            latestOwnerGrant?.IsInitial == true ? ownerGrantOutbox?.CorrelationId : null, missingRestoringGrant);
    }

    private static bool IsCollaborativeGrantActive(TaskCollaborativeMlConsentEvent? decision, DateTime accessSince) =>
        decision is { Granted: true, PolicyVersion: TaskCollaborativeMlConsentEvent.CurrentPolicyVersion } &&
        SameMicroseconds(decision.AccessStartedAtUtc, accessSince);

    private static long Microseconds(DateTime value) => value.Ticks / TimeSpan.TicksPerMicrosecond;

    private static bool SameMicroseconds(DateTime left, DateTime right) => Microseconds(left) == Microseconds(right);

    private TaskTrackerDbContext CreateContext() => new(new DbContextOptionsBuilder<TaskTrackerDbContext>()
        .UseNpgsql(connections.Source).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options);

    private static Task<int?[]?> ReadParticipantsAsync(TaskTrackerDbContext context, SafeEvent item, CancellationToken ct)
    {
        var taskId = item.TaskId;
        var id = item.SourceId;
        var childId = item.Envelope.AggregateId;
        var revoked = item.Envelope.EventType is ClaimedEvent.OwnerRevoked or ClaimedEvent.CollaborativeRevoked;
        var deleted = item.Envelope.EventType == ClaimedEvent.TaskDeleted;
        return item.Envelope.SourceType switch
        {
            "TaskActivities" => context.TaskActivities.Where(a => a.Id == id && a.TaskRequestId == taskId &&
                    (!deleted || a.ActivityType == TaskActivityType.TaskDeleted))
                .Select(a => new int?[] { a.ActorUserId, a.TargetUserId, a.Invitation == null ? null : a.Invitation.InvitedUserId,
                    a.Invitation == null ? null : a.Invitation.InvitedByUserId, a.Submission == null ? null : a.Submission.SubmittedByUserId,
                    a.Review == null ? null : a.Review.ReviewerUserId }).SingleOrDefaultAsync(ct),
            "TaskPlanningSnapshots" => context.TaskPlanningSnapshots.Where(a => a.Id == id && a.TaskRequestId == taskId)
                .Select(a => new int?[] { a.TaskRequest.OwnerId }).SingleOrDefaultAsync(ct),
            "TaskPlanningRevisions" => context.TaskPlanningRevisions.Where(a => a.Id == id && a.TaskRequestId == taskId)
                .Select(a => new int?[] { a.ChangedByUserId }).SingleOrDefaultAsync(ct),
            "SubTaskActivities" => context.SubTaskActivities.Where(a => a.Id == id && a.TaskRequestId == taskId && a.SubTaskId == childId)
                .Select(a => new int?[] { a.ActorUserId, a.TargetUserId, a.Submission == null ? null : a.Submission.SubmittedByUserId,
                    a.Review == null ? null : a.Review.ReviewerUserId }).SingleOrDefaultAsync(ct),
            "SubTaskPlanningSnapshots" => context.SubTaskPlanningSnapshots.Where(a => a.SubTaskId == id && a.SubTaskId == childId && a.TaskRequestId == taskId)
                .Select(a => new int?[] { a.CreatedByUserId, a.InitialPlan.AssigneeUserId }).SingleOrDefaultAsync(ct),
            "SubTaskPlanningRevisions" => context.SubTaskPlanningRevisions.Where(a => a.SubTaskId == id && a.SubTaskId == childId &&
                    a.TaskRequestId == taskId && a.SubTaskVersion == item.SubTaskVersion)
                .Select(a => new int?[] { a.ChangedByUserId, a.Before.AssigneeUserId, a.After.AssigneeUserId }).SingleOrDefaultAsync(ct),
            "WorkspaceMembers" => context.TaskRequests.Where(t => t.Id == taskId && t.WorkspaceId != null &&
                    context.WorkspaceMembers.Any(m => m.Id == id && m.WorkspaceId == t.WorkspaceId))
                .Select(t => new int?[] { t.OwnerId }).SingleOrDefaultAsync(ct),
            "TaskMlConsentEvents" => context.TaskMlConsentEvents.Where(a => a.Id == id && a.TaskRequestId == taskId && a.Granted != revoked)
                .Select(a => new int?[] { a.ActorUserId }).SingleOrDefaultAsync(ct),
            "TaskCollaborativeMlConsentEvents" => context.TaskCollaborativeMlConsentEvents.Where(a => a.Id == id && a.TaskRequestId == taskId && a.Granted != revoked)
                .Select(a => new int?[] { a.ActorUserId }).SingleOrDefaultAsync(ct),
            "TaskMessages" => context.TaskMessages.Where(a => a.Id == id && a.TaskRequestId == taskId)
                .Select(a => new int?[] { a.SenderUserId }).SingleOrDefaultAsync(ct),
            "TaskAttachments" => context.TaskAttachments.Where(a => a.Id == id && a.TaskRequestId == taskId)
                .Select(a => new int?[] { a.UploaderUserId, a.DeletedByUserId, a.TaskMessage == null ? null : a.TaskMessage.SenderUserId,
                    a.TaskSubmission == null ? null : a.TaskSubmission.SubmittedByUserId,
                    a.SubTaskSubmission == null ? null : a.SubTaskSubmission.SubmittedByUserId }).SingleOrDefaultAsync(ct),
            _ => throw new InvalidAnalyticsEventException("unsupported_provenance")
        };
    }
}
