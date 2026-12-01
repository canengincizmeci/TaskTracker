using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Analytics.Worker;

public sealed class CreationDelayDataset
{
    private const int MaxTasks = 250;
    private const int MaxEvents = 50_000;
    private readonly WorkerConnections connections;
    private readonly SourceConsent consent;
    private readonly byte[] key;
    private readonly string gitSha;

    public CreationDelayDataset(WorkerConnections connections, byte[] key, string gitSha)
    {
        if (key.Length < 32) throw new ArgumentException("The dataset key requires at least 32 bytes.", nameof(key));
        if (gitSha.Length != 40 || !gitSha.All(char.IsAsciiHexDigit))
            throw new ArgumentException("A full Git SHA is required.", nameof(gitSha));
        this.connections = connections;
        consent = new(connections);
        this.key = key.ToArray();
        this.gitSha = gitSha.ToLowerInvariant();
    }

    public async Task<CreationDelayReference> BuildAsync(CreationDelayScope scope, DateTime labelCutoffAtUtc,
        CancellationToken ct = default)
    {
        ValidateScope(scope, labelCutoffAtUtc);
        await using var source = CreateSourceContext();
        await VerifyRequesterAsync(source, scope, ct);
        var taskIds = await AuthorizedTasks(source, scope).Where(t => t.CreatedAt <= labelCutoffAtUtc)
            .OrderBy(t => t.Id).Select(t => t.Id).Take(MaxTasks + 1).ToArrayAsync(ct);
        if (taskIds.Length > MaxTasks)
            throw new InvalidOperationException("Dataset has more than 250 candidate tasks. Select a narrower scope.");

        var evaluated = await CollectAsync(scope, labelCutoffAtUtc, taskIds, ct);
        var manifest = new CreationDelayManifest(CreationDelayLabels.Version, gitSha, 1, CreationDelayLabels.Policy,
            labelCutoffAtUtc, scope, Checkpoint(evaluated.Examples),
            evaluated.Examples.Select(x => x.Lineage).ToArray(), evaluated.Exclusions);
        return new(manifest, Sign("manifest", JsonSerializer.SerializeToUtf8Bytes(manifest, CreationDelayJson.Options)));
    }

    public async Task<IReadOnlyList<CreationDelayRow>> ReadAsync(CreationDelayReference reference,
        CreationDelayScope scope, CancellationToken ct = default)
    {
        if (reference is not { Manifest.Lineage.Count: <= MaxTasks, Signature.Length: 64 })
            throw new InvalidOperationException("The dataset reference is invalid for this scope or build.");
        var manifest = reference.Manifest;
        ValidateScope(scope, manifest.LabelCutoffAtUtc);
        var signature = Sign("manifest", JsonSerializer.SerializeToUtf8Bytes(manifest, CreationDelayJson.Options));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(signature),
                Encoding.ASCII.GetBytes(reference.Signature)) ||
            manifest.Scope != scope || manifest.GitSha != gitSha ||
            manifest.DatasetVersion != CreationDelayLabels.Version || manifest.EventSchemaVersion != 1 ||
            manifest.EligibilityPolicy != CreationDelayLabels.Policy)
            throw new InvalidOperationException("The dataset reference is invalid for this scope or build.");

        var ids = manifest.Lineage.Select(x => x.SourceTaskId).ToArray();
        var evaluated = await CollectAsync(scope, manifest.LabelCutoffAtUtc, ids, ct);
        if (evaluated.Examples.Count != ids.Length || Checkpoint(evaluated.Examples) != manifest.SourceCheckpointSha256)
            throw new InvalidOperationException("The dataset reference is unavailable. Rebuild from current eligible evidence.");

        return evaluated.Examples.Select(x => x.Example.Row).ToArray();
    }

    private async Task<CollectionResult> CollectAsync(CreationDelayScope scope, DateTime cutoff, int[] ids, CancellationToken ct)
    {
        // Bound locks and fail closed if the source cannot be checked. No raw predictor rows are persisted.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        ct = timeout.Token;
        await using var source = CreateSourceContext();
        await using var sourceTx = await source.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await source.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);
        await LockSourceScopeAsync(source, scope, ids, ct);
        await VerifyRequesterAsync(source, scope, ct);
        var tasks = await AuthorizedTasks(source, scope).Where(t => ids.Contains(t.Id) && t.CreatedAt <= cutoff)
            .OrderBy(t => t.Id).Select(t => new
            {
                t.Id, t.CreatedAt, t.MlConsentGrantedAt, t.Status,
                HasLaterTransition = source.TaskActivities.Any(a => a.TaskRequestId == t.Id &&
                    a.CreatedAt > cutoff && a.ToStatus.HasValue)
            }).ToArrayAsync(ct);
        var taskIds = tasks.Select(x => x.Id).ToArray();

        var snapshots = await source.TaskPlanningSnapshots.Where(x => taskIds.Contains(x.TaskRequestId))
            .ToDictionaryAsync(x => x.TaskRequestId, ct);
        var history = await ReadSourceHistoryAsync(source, taskIds, cutoff, ct);
        var target = await ReadTargetAsync(taskIds, cutoff, ct);
        var examples = new List<AuthorizedExample>();
        var exclusions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            var outcome = CreationDelayLabels.Evaluate(task.Id,
                Sign("task", Encoding.UTF8.GetBytes(task.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                task.CreatedAt, cutoff, snapshots.GetValueOrDefault(task.Id), history[task.Id].ToArray(), target[task.Id].ToArray());
            if (outcome.Example is not { } example)
            {
                Count(exclusions, outcome.Reason!);
                continue;
            }
            if (task.Status != TaskStatus.Completed && !task.HasLaterTransition)
            {
                Count(exclusions, "incomplete_or_inconsistent_lifecycle");
                continue;
            }
            var verdicts = await consent.EvaluateBatchAsync(source, example.Events, ct);
            if (verdicts.Any(v => v.Verdict != ConsentVerdict.Authorized))
            {
                Count(exclusions, "analytics_consent_epoch_ineligible");
                continue;
            }
            var epoch = await ReadConsentEpochAsync(source, task.Id, task.MlConsentGrantedAt!.Value, ct);
            var lineage = new CreationDelayLineage(task.Id, example.Row.SnapshotEventId, example.CreationId,
                example.CompletionId, example.Events.Select(x => x.Envelope.EventId).ToArray(), epoch);
            examples.Add(new(example, lineage));
        }
        // This is the release authorization point. Later managed reads repeat the same gate.
        await sourceTx.CommitAsync(ct);
        return new(examples, exclusions);
    }

    private static IQueryable<TaskRequest> AuthorizedTasks(TaskTrackerDbContext source, CreationDelayScope scope)
    {
        var query = new EfTaskMlDatasetDal(source).AuthorizedTasks(scope.RequesterUserId, scope.WorkspaceId);
        return scope.TaskId is int taskId ? query.Where(t => t.Id == taskId) : query;
    }

    private static async Task VerifyRequesterAsync(TaskTrackerDbContext source, CreationDelayScope scope, CancellationToken ct)
    {
        if (!await source.Users.AnyAsync(u => u.Id == scope.RequesterUserId && u.Status, ct) ||
            (scope.WorkspaceId is int workspaceId && !await source.WorkspaceMembers.AnyAsync(m =>
                m.WorkspaceId == workspaceId && m.UserId == scope.RequesterUserId && m.IsActive, ct)))
            throw new InvalidOperationException("The dataset requester does not have current access.");
    }

    private static async Task LockSourceScopeAsync(TaskTrackerDbContext source, CreationDelayScope scope, int[] taskIds,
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

    private static async Task<ILookup<int, CreationDelayActivity>> ReadSourceHistoryAsync(TaskTrackerDbContext source,
        int[] taskIds, DateTime cutoff, CancellationToken ct)
    {
        var rows = await source.TaskActivities.Where(a => taskIds.Contains(a.TaskRequestId) && a.CreatedAt <= cutoff &&
                (a.ToStatus.HasValue || CreationDelayLabels.LifecycleTypes.Contains(a.ActivityType)))
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new
            {
                a.TaskRequestId,
                Proof = new CreationDelayActivity(a.Id, a.CreatedAt, a.ActivityType, a.FromStatus, a.ToStatus,
                    a.SubmissionId, a.ReviewId,
                    (a.SubmissionId == null || a.Submission!.TaskRequestId == a.TaskRequestId) &&
                    (a.ActivityType != TaskActivityType.SubmissionCreated ||
                        (a.SubmissionId != null && a.Submission!.CreatedAt == a.CreatedAt &&
                            a.Submission.SubmittedByUserId == a.ActorUserId)) &&
                    (a.ReviewId == null || (a.Review!.TaskSubmissionId == a.SubmissionId &&
                        a.Review.CreatedAt == a.CreatedAt && a.Review.ReviewerUserId == a.ActorUserId &&
                        (a.ActivityType == TaskActivityType.SubmissionApproved
                            ? a.Review.Decision == TaskReviewDecision.Approved
                            : a.Review.Decision == TaskReviewDecision.ChangesRequested))))
            }).Take(MaxEvents + 1).ToArrayAsync(ct);
        if (rows.Length > MaxEvents) throw new InvalidOperationException("Dataset source history exceeded its event limit.");
        return rows.ToLookup(x => x.TaskRequestId, x => x.Proof);
    }

    private async Task<ILookup<int, CreationDelayEvidence>> ReadTargetAsync(int[] ids, DateTime cutoff, CancellationToken ct)
    {
        // One PostgreSQL statement is one visibility snapshot. The manifest pins the exact verified event set.
        await using var command = connections.Target.CreateCommand("""
            SELECT e.source_task_id, e.source_sequence_no, e.event_id, e.event_type, e.schema_version,
                e.aggregate_type, e.aggregate_id, e.occurred_at_utc, e.correlation_id, e.causation_id,
                e.source_type, e.source_key, e.payload::text,
                EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
                    AND o.object_type = 'task' AND o.object_id = e.source_task_id AND o.qualifier = 'scope'),
                r.disposition = 'delivered' AND r.source_sequence_no = e.source_sequence_no
            FROM analytics.events e JOIN analytics.event_receipts r USING (event_id)
            WHERE e.source_task_id = ANY(@ids) AND e.occurred_at_utc <= @cutoff AND
                (e.event_type = ANY(@types) OR
                    (e.source_type = 'TaskActivities' AND e.payload ->> 'toStatus' IS NOT NULL))
            LIMIT @limit
            """);
        command.Parameters.AddWithValue("ids", ids);
        command.Parameters.AddWithValue("cutoff", cutoff);
        command.Parameters.AddWithValue("types", CreationDelayLabels.LifecycleTypes.Select(t => "task.activity." + t)
            .Prepend("task.plan.snapshot").ToArray());
        command.Parameters.AddWithValue("limit", MaxEvents + 1);
        var rows = new List<(int TaskId, CreationDelayEvidence Evidence)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var envelope = new ClaimedEvent(reader.GetInt64(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4),
                reader.GetString(5), reader.GetInt32(6), reader.GetDateTime(7), reader.GetGuid(8), reader.GetGuid(9),
                reader.GetString(10), reader.GetString(11), reader.GetString(12), Guid.Empty, Guid.Empty, 0);
            rows.Add((reader.GetInt32(0), new(envelope, reader.GetBoolean(13), reader.GetBoolean(14))));
        }
        if (rows.Count > MaxEvents) throw new InvalidOperationException("Dataset Analytics history exceeded its event limit.");
        return rows.ToLookup(x => x.TaskId, x => x.Evidence);
    }

    private static async Task<string> ReadConsentEpochAsync(TaskTrackerDbContext source, int taskId,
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

    private TaskTrackerDbContext CreateSourceContext() => new(new DbContextOptionsBuilder<TaskTrackerDbContext>()
        .UseNpgsql(connections.Source).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).Options);

    private static string Checkpoint(IEnumerable<AuthorizedExample> examples) =>
        CreationDelayJson.Digest(examples.Select(e => new { e.Lineage, e.Example.Row, e.Example.Events }));

    private string Sign(string purpose, byte[] data)
    {
        byte[] tagged = [.. Encoding.ASCII.GetBytes(purpose + "\0"), .. data];
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, tagged));
    }

    private static void ValidateScope(CreationDelayScope scope, DateTime cutoff)
    {
        if (scope.RequesterUserId <= 0 || scope.WorkspaceId is <= 0 || scope.TaskId is <= 0 ||
            cutoff.Kind != DateTimeKind.Utc || cutoff > DateTime.UtcNow || cutoff.Ticks % TimeSpan.TicksPerMicrosecond != 0)
            throw new ArgumentException("Positive identifiers and a nonfuture UTC cutoff at microsecond precision are required.");
    }

    private static void Count(SortedDictionary<string, int> counts, string reason) =>
        counts[reason] = counts.GetValueOrDefault(reason) + 1;

    private sealed record AuthorizedExample(CreationDelayExample Example, CreationDelayLineage Lineage);
    private sealed record CollectionResult(List<AuthorizedExample> Examples, SortedDictionary<string, int> Exclusions);
}
