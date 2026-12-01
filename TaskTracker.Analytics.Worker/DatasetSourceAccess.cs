using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Analytics.Worker;

internal static class DatasetSourceAccess
{
    internal static async Task VerifyRequesterAsync(TaskTrackerDbContext source, CreationDelayScope scope, CancellationToken ct)
    {
        if (!await source.Users.AnyAsync(u => u.Id == scope.RequesterUserId && u.Status, ct) ||
            (scope.WorkspaceId is int workspaceId && !await source.WorkspaceMembers.AnyAsync(m =>
                m.WorkspaceId == workspaceId && m.UserId == scope.RequesterUserId && m.IsActive, ct)))
            throw new InvalidOperationException("The dataset requester does not have current access.");
    }

    internal static async Task LockSourceScopeAsync(TaskTrackerDbContext source, CreationDelayScope scope, int[] taskIds,
        CancellationToken ct)
    {
        // Use the domain's workspace-then-task lock order. Task locks also exclude shared subtask/contribution writers.
        var workspaceIds = await source.TaskRequests.Where(t => taskIds.Contains(t.Id) && t.WorkspaceId.HasValue)
            .Select(t => t.WorkspaceId!.Value).Distinct().ToArrayAsync(ct);
        if (scope.WorkspaceId is int workspaceId) workspaceIds = [.. workspaceIds, workspaceId];
        await source.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT "Id" FROM "Users" WHERE "Id" = {scope.RequesterUserId} FOR SHARE
            """, ct);
        await source.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT "Id" FROM "Workspaces" WHERE "Id" = ANY({workspaceIds}) ORDER BY "Id" FOR SHARE
            """, ct);
        await source.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT "Id" FROM "TaskRequests" WHERE "Id" = ANY({taskIds}) ORDER BY "Id" FOR NO KEY UPDATE
            """, ct);
    }

    internal static async Task<string> ReadConsentEpochAsync(TaskTrackerDbContext source, int taskId,
        DateTime ownerGrantAtUtc, CancellationToken ct)
    {
        var ownerDecision = await source.TaskMlConsentEvents.Where(e => e.TaskRequestId == taskId).OrderByDescending(e => e.Id)
            .Select(e => (int?)e.Id).FirstOrDefaultAsync(ct);
        var collaborativeDecisions = await source.TaskCollaborativeMlConsentEvents.Where(e => e.TaskRequestId == taskId &&
                !source.TaskCollaborativeMlConsentEvents.Any(newer => newer.TaskRequestId == taskId &&
                    newer.ActorUserId == e.ActorUserId && newer.Id > e.Id))
            .OrderBy(e => e.Id).Select(e => e.Id).ToArrayAsync(ct);
        var scopeTransitions = await source.AnalyticsOutboxMessages.Where(e => e.AggregateType == "task" &&
                e.AggregateId == taskId && (e.EventType == ClaimedEvent.ScopeInvalidated || e.EventType == ClaimedEvent.ParticipantRemoved))
            .OrderBy(e => e.SequenceNo).Select(e => e.EventId).ToArrayAsync(ct);
        return CreationDelayJson.Digest(new { ownerGrantAtUtc, ownerDecision, collaborativeDecisions, scopeTransitions,
            OwnerPolicy = TaskMlConsentEvent.CurrentPolicyVersion, CollaborativePolicy = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion });
    }

    internal static TaskTrackerDbContext CreateSourceContext(WorkerConnections connections) => new(new DbContextOptionsBuilder<TaskTrackerDbContext>()
        .UseNpgsql(connections.Source).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options);

}
