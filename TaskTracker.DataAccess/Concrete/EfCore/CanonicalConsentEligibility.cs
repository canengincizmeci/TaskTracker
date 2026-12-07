using System.Data;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.DataAccess.Concrete.EfCore;

public enum WorkingAccessEpochStatus
{
    NoEpochRecords,
    Open,
    WorkingAccessClosed,
    MissingFreshConsent
}

public enum EventWorkingAccessStatus
{
    NoEpochRecords,
    MatchedOpenEpoch,
    SupersededEpoch,
    AmbiguousOrGap
}

public readonly record struct EventWorkingAccessResolution(EventWorkingAccessStatus Status, int? EpochId = null);

public enum ParticipationPeriodOutcome
{
    Authorized,
    AwaitingConsent,
    SuppressEventOnly
}

public sealed class TaskConsentSnapshot
{
    public required bool HasSchema { get; init; }
    public required Dictionary<int, List<TaskWorkingAccessEpoch>> WorkingAccessEpochsByUser { get; init; }
    public required Dictionary<int, SubTaskAssignment> AssignmentsById { get; init; }
    public required Dictionary<int, List<SubTaskAssignment>> AssignmentsBySubTask { get; init; }
    public required Dictionary<int, List<SubTaskParticipationConsentEvent>> ParticipationEventsByAssignment { get; init; }
    public required HashSet<int> SubTasksWithAssignments { get; init; }
}

public static class CanonicalConsentEligibility
{
    private sealed record AccessInterval(int OpenEpochId, DateTime StartUtc, DateTime? EndUtc, bool IsClosed);

    public static async Task<bool> HasWorkingAccessEpochSchemaAsync(TaskTrackerDbContext context, CancellationToken ct = default)
    {
        if (!context.Database.IsNpgsql())
            return true;

        var connection = context.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
            await connection.OpenAsync(ct);

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT to_regclass('public."TaskWorkingAccessEpochs"') IS NOT NULL
                   AND to_regclass('public."SubTaskParticipationConsentEvents"') IS NOT NULL
                """;
            return await command.ExecuteScalarAsync(ct) is true;
        }
        finally
        {
            if (shouldClose)
                await connection.CloseAsync();
        }
    }

    public static async Task<TaskConsentSnapshot> LoadTaskSnapshotAsync(
        TaskTrackerDbContext context,
        int taskId,
        CancellationToken ct = default)
    {
        var hasSchema = await HasWorkingAccessEpochSchemaAsync(context, ct);
        if (!hasSchema)
        {
            return new TaskConsentSnapshot
            {
                HasSchema = false,
                WorkingAccessEpochsByUser = [],
                AssignmentsById = [],
                AssignmentsBySubTask = [],
                ParticipationEventsByAssignment = [],
                SubTasksWithAssignments = []
            };
        }

        var epochs = await context.TaskWorkingAccessEpochs
            .AsNoTracking()
            .Where(x => x.TaskRequestId == taskId)
            .OrderBy(x => x.EpochSequence)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

        var assignments = await context.SubTaskAssignments
            .AsNoTracking()
            .Where(x => x.SubTask.TaskRequestId == taskId)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        var participationEvents = await context.SubTaskParticipationConsentEvents
            .AsNoTracking()
            .Where(x => x.TaskRequestId == taskId)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        return new TaskConsentSnapshot
        {
            HasSchema = true,
            WorkingAccessEpochsByUser = epochs
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            AssignmentsById = assignments.ToDictionary(x => x.Id),
            AssignmentsBySubTask = assignments
                .GroupBy(x => x.SubTaskId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            ParticipationEventsByAssignment = participationEvents
                .GroupBy(x => x.SubTaskAssignmentId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            SubTasksWithAssignments = assignments.Select(x => x.SubTaskId).ToHashSet()
        };
    }

    public static WorkingAccessEpochStatus EvaluateUserWorkingAccessEpoch(
        IReadOnlyList<TaskWorkingAccessEpoch>? userEpochs,
        bool isOwner,
        DateTime? ownerGrantedAtUtc,
        TaskCollaborativeMlConsentEvent? latestCollaborative,
        bool requireCollaborativeConsent)
    {
        if (userEpochs is null || userEpochs.Count == 0)
            return WorkingAccessEpochStatus.NoEpochRecords;

        var latest = userEpochs[^1];
        if (latest.AccessEndedAtUtc.HasValue)
            return WorkingAccessEpochStatus.WorkingAccessClosed;

        var hasPriorClosed = false;
        for (var i = 0; i < userEpochs.Count - 1; i++)
        {
            if (userEpochs[i].AccessEndedAtUtc.HasValue)
            {
                hasPriorClosed = true;
                break;
            }
        }

        if (!hasPriorClosed)
            return WorkingAccessEpochStatus.Open;

        var latestStartUs = Microseconds(latest.AccessStartedAtUtc);
        if (isOwner && (!ownerGrantedAtUtc.HasValue || Microseconds(ownerGrantedAtUtc.Value) < latestStartUs))
            return WorkingAccessEpochStatus.MissingFreshConsent;

        if (requireCollaborativeConsent)
        {
            if (latestCollaborative is not { Granted: true, PolicyVersion: TaskCollaborativeMlConsentEvent.CurrentPolicyVersion } ||
                Microseconds(latestCollaborative.OccurredAtUtc) < latestStartUs)
            {
                return WorkingAccessEpochStatus.MissingFreshConsent;
            }
        }

        return WorkingAccessEpochStatus.Open;
    }

    public static EventWorkingAccessResolution ResolveEventWorkingAccessEpoch(
        IReadOnlyList<TaskWorkingAccessEpoch>? userEpochs,
        DateTime eventOccurredAtUtc)
    {
        if (userEpochs is null || userEpochs.Count == 0)
            return new(EventWorkingAccessStatus.NoEpochRecords);

        var intervals = BuildIntervals(userEpochs);
        if (intervals.Count == 1 && !intervals[0].IsClosed)
            return new(EventWorkingAccessStatus.MatchedOpenEpoch, intervals[0].OpenEpochId);

        var eventUs = Microseconds(eventOccurredAtUtc);
        AccessInterval? matched = null;
        var matchCount = 0;

        foreach (var interval in intervals)
        {
            var startUs = Microseconds(interval.StartUtc);
            if (eventUs < startUs)
                continue;

            if (interval.EndUtc.HasValue && eventUs > Microseconds(interval.EndUtc.Value))
                continue;

            matched = interval;
            matchCount++;
        }

        if (matchCount != 1 || matched is null)
            return new(EventWorkingAccessStatus.AmbiguousOrGap);

        if (matched.IsClosed)
            return new(EventWorkingAccessStatus.SupersededEpoch);

        return new(EventWorkingAccessStatus.MatchedOpenEpoch, matched.OpenEpochId);
    }

    public static ParticipationPeriodOutcome EvaluateParticipationPeriod(
        SubTaskAssignment assignment,
        DateTime eventOccurredAtUtc,
        long eventSequenceNo,
        TaskConsentSnapshot snapshot,
        IReadOnlyDictionary<int, long> participationRestoreSequences,
        bool retentionExpired)
    {
        if (!snapshot.HasSchema)
            return ParticipationPeriodOutcome.Authorized;

        if (!snapshot.ParticipationEventsByAssignment.TryGetValue(assignment.Id, out var events) || events.Count == 0)
        {
            return assignment.RemovedAtUtc.HasValue || retentionExpired
                ? ParticipationPeriodOutcome.SuppressEventOnly
                : ParticipationPeriodOutcome.AwaitingConsent;
        }

        var latest = events[^1];
        if (!latest.Granted || latest.PolicyVersion != SubTaskParticipationConsentEvent.CurrentPolicyVersion)
            return ParticipationPeriodOutcome.SuppressEventOnly;

        var hasPriorRevocation = false;
        SubTaskParticipationConsentEvent? restoringGrant = null;
        foreach (var decision in events)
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
            if (Microseconds(eventOccurredAtUtc) < Microseconds(restoringGrant.OccurredAtUtc))
                return ParticipationPeriodOutcome.SuppressEventOnly;

            if (participationRestoreSequences.TryGetValue(restoringGrant.Id, out var restoreSeq) &&
                eventSequenceNo < restoreSeq)
            {
                return ParticipationPeriodOutcome.SuppressEventOnly;
            }
        }

        if (snapshot.WorkingAccessEpochsByUser.TryGetValue(assignment.UserId, out var userEpochs) && userEpochs.Count > 0)
        {
            if (latest.WorkingAccessEpochId is not int grantEpochId)
                return ParticipationPeriodOutcome.SuppressEventOnly;

            var grantEpoch = userEpochs.FirstOrDefault(e => e.Id == grantEpochId);
            if (grantEpoch is null || grantEpoch.AccessEndedAtUtc.HasValue)
                return ParticipationPeriodOutcome.SuppressEventOnly;

            if (userEpochs.Any(e => e.EpochSequence > grantEpoch.EpochSequence && e.AccessEndedAtUtc.HasValue))
                return ParticipationPeriodOutcome.SuppressEventOnly;

            var eventEpoch = ResolveEventWorkingAccessEpoch(userEpochs, eventOccurredAtUtc);
            if (eventEpoch.Status != EventWorkingAccessStatus.MatchedOpenEpoch || eventEpoch.EpochId != grantEpochId)
                return ParticipationPeriodOutcome.SuppressEventOnly;
        }

        return ParticipationPeriodOutcome.Authorized;
    }

    public static async Task<bool> IsDirectCsvTaskCanonicalEligibleAsync(
        TaskTrackerDbContext context,
        int taskId,
        int ownerId,
        CancellationToken ct = default)
    {
        var snapshot = await LoadTaskSnapshotAsync(context, taskId, ct);
        if (!snapshot.HasSchema)
            return true;

        // Direct CSV requires unbroken working-access epochs for owner and all contributors/participants.
        foreach (var pair in snapshot.WorkingAccessEpochsByUser)
        {
            if (pair.Value.Count == 0)
                continue;

            var latest = pair.Value[^1];
            if (latest.AccessEndedAtUtc.HasValue)
                return false;

            if (pair.Value.Any(e => e.AccessEndedAtUtc.HasValue))
                return false;
        }

        // Every SubTaskAssignment on the task must have an unbroken participation-1.0 consent grant
        // tied to an open working-access epoch (when epoch records exist).
        foreach (var assignment in snapshot.AssignmentsById.Values)
        {
            if (!snapshot.ParticipationEventsByAssignment.TryGetValue(assignment.Id, out var events) || events.Count == 0)
                return false;

            if (events.Any(e => !e.Granted))
                return false;

            var latest = events[^1];
            if (latest.PolicyVersion != SubTaskParticipationConsentEvent.CurrentPolicyVersion)
                return false;

            if (snapshot.WorkingAccessEpochsByUser.TryGetValue(assignment.UserId, out var userEpochs) && userEpochs.Count > 0)
            {
                if (latest.WorkingAccessEpochId is not int grantEpochId)
                    return false;

                var grantEpoch = userEpochs.FirstOrDefault(e => e.Id == grantEpochId);
                if (grantEpoch is null || grantEpoch.AccessEndedAtUtc.HasValue)
                    return false;
            }
        }

        // Fail closed if any participant-scoped SubTaskActivity has a missing AssignmentId (and no linked Submission.AssignmentId).
        var participantActivitiesMissingAssignment = await context.SubTaskActivities
            .AsNoTracking()
            .Where(a => a.TaskRequestId == taskId && a.AssignmentId == null &&
                (a.SubmissionId == null || a.Submission!.AssignmentId == null))
            .Select(a => new { a.SubTaskId, a.ActorUserId, a.ActivityType })
            .ToListAsync(ct);

        foreach (var act in participantActivitiesMissingAssignment)
        {
            if (RequiresAssignmentId(act.ActivityType, act.ActorUserId, ownerId))
            {
                return false;
            }
        }

        return true;
    }

    public static bool RequiresAssignmentId(
        TaskActivityType activityType,
        int actorUserId,
        int ownerId) =>
        activityType is TaskActivityType.UserAssigned
            or TaskActivityType.UserUnassigned
            or TaskActivityType.WorkStarted
            or TaskActivityType.SubmissionCreated
            or TaskActivityType.ChangesRequested
            or TaskActivityType.SubmissionApproved
            or TaskActivityType.ResponsibilityReset
        || actorUserId != ownerId;

    private static List<AccessInterval> BuildIntervals(IReadOnlyList<TaskWorkingAccessEpoch> userEpochs)
    {
        var intervals = new List<AccessInterval>(userEpochs.Count);
        TaskWorkingAccessEpoch? pendingOpen = null;

        foreach (var epoch in userEpochs)
        {
            if (!epoch.AccessEndedAtUtc.HasValue)
            {
                if (pendingOpen is not null)
                {
                    intervals.Add(new AccessInterval(pendingOpen.Id, pendingOpen.AccessStartedAtUtc, null, IsClosed: false));
                }
                pendingOpen = epoch;
            }
            else
            {
                if (pendingOpen is not null)
                {
                    intervals.Add(new AccessInterval(pendingOpen.Id, pendingOpen.AccessStartedAtUtc, epoch.AccessEndedAtUtc, IsClosed: true));
                    pendingOpen = null;
                }
                else
                {
                    intervals.Add(new AccessInterval(epoch.Id, epoch.AccessStartedAtUtc, epoch.AccessEndedAtUtc, IsClosed: true));
                }
            }
        }

        if (pendingOpen is not null)
        {
            intervals.Add(new AccessInterval(pendingOpen.Id, pendingOpen.AccessStartedAtUtc, null, IsClosed: false));
        }

        return intervals;
    }

    public static long Microseconds(DateTime value) => value.Ticks / TimeSpan.TicksPerMicrosecond;
    public static bool SameMicroseconds(DateTime left, DateTime right) => Microseconds(left) == Microseconds(right);
}
