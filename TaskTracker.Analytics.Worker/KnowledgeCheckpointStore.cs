using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Core.DataAccess;
using TaskTracker.DataAccess.Concrete.EfCore;

namespace TaskTracker.Analytics.Worker;

public sealed class KnowledgeCheckpointStore(WorkerConnections connections)
{
    internal const int MaxEvents = 10_000;
    internal const int EventSchemaVersion = 1;
    internal const int ProjectionVersion = 1;
    private readonly SourceConsent consent = new(connections);

    internal static readonly string[] ControlSources =
    [
        "TaskMlConsentEvents", "TaskCollaborativeMlConsentEvents", "SubTaskParticipationConsentEvents",
        "TaskWorkingAccessEpochs", "WorkspaceActivities", "WorkspaceMembers"
    ];

    public Task<KnowledgeCheckpoint> CaptureAsync(KnowledgeScope scope, CancellationToken ct = default) =>
        WithSourceAccessAsync(scope, async (source, epoch, hasSnapshot, token) =>
        {
            await using var connection = await connections.Target.OpenConnectionAsync(token);
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await using (var timeout = new NpgsqlCommand("SET LOCAL lock_timeout = '2s'", connection, tx))
                await timeout.ExecuteNonQueryAsync(token);
            await AnalyticsStore.LockTaskAsync(tx, scope.TaskId, token);

            var observed = await ObserveAsync(tx, scope.TaskId, token);
            var events = await SelectAuthorizedAsync(source, observed.Events, token);
            var ids = EventIds(events);
            var checkpoint = new KnowledgeCheckpoint(Guid.NewGuid(), default, observed.CutoffUtc, scope, epoch,
                CreationDelayJson.Digest(ids), ContentDigest(events), ids.Length, EventSchemaVersion, ProjectionVersion, hasSnapshot);
            await InsertAvailabilityAsync(tx, ids, observed.CutoffUtc, token);
            checkpoint = await InsertCheckpointAsync(tx, checkpoint, ids, token);
            await tx.CommitAsync(token);
            return checkpoint;
        }, ct);

    public async Task<EventPrefix> ReadAsync(KnowledgeScope scope, Guid checkpointId,
        DateTime? predictionAtUtc = null, CancellationToken ct = default) =>
        (await ReadVerifiedAsync<object?>(scope, checkpointId, predictionAtUtc, (_, _, _) => Task.FromResult<object?>(null), ct)).Prefix;

    internal async Task<(EventPrefix Prefix, T Evidence)> ReadVerifiedAsync<T>(KnowledgeScope scope, Guid checkpointId,
        DateTime? predictionAtUtc, Func<TaskTrackerDbContext, EventPrefix, CancellationToken, Task<T>> readEvidence,
        CancellationToken ct)
    {
        if (checkpointId == Guid.Empty || (predictionAtUtc.HasValue &&
            (predictionAtUtc.Value.Kind != DateTimeKind.Utc ||
                predictionAtUtc.Value.Ticks % TimeSpan.TicksPerMicrosecond != 0)))
            throw new ArgumentException("A checkpoint ID and a UTC prediction timestamp at microsecond precision are required.");

        return await WithSourceAccessAsync(scope, async (source, epoch, _, token) =>
        {
            await using var connection = await connections.Target.OpenConnectionAsync(token);
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var checkpoint = await ReadCheckpointAsync(tx, scope, checkpointId, token);
            if (checkpoint is null || checkpoint.ConsentEpochSha256 != epoch ||
                checkpoint.ProjectionVersion != ProjectionVersion || checkpoint.EventSchemaVersion != EventSchemaVersion)
                throw Unavailable();
            var prediction = predictionAtUtc ?? checkpoint.KnowledgeCutoffUtc;
            if (prediction < checkpoint.KnowledgeCutoffUtc)
                throw new ArgumentException("Prediction time precedes the checkpoint. Use a checkpoint observed by that time.");

            var events = await ReadMembersAsync(tx, checkpoint, token);
            var ids = EventIds(events);
            if (ids.Length != checkpoint.EventCount || CreationDelayJson.Digest(ids) != checkpoint.EventSetSha256 ||
                ContentDigest(events) != checkpoint.ContentSha256 ||
                (await SelectAuthorizedAsync(source, events, token)).Length != events.Length)
                throw Unavailable();
            await tx.CommitAsync(token);
            var prefix = EventPrefixOrdering.Build(checkpoint, prediction, events);
            return (prefix, await readEvidence(source, prefix, token));
        }, ct);
    }

    private async Task<T> WithSourceAccessAsync<T>(KnowledgeScope scope,
        Func<TaskTrackerDbContext, string, bool, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        if (scope.RequesterUserId <= 0 || scope.TaskId <= 0 || scope.WorkspaceId is <= 0)
            throw new ArgumentException("Requester, task and optional workspace identifiers must be positive.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var access = new CreationDelayScope(scope.RequesterUserId, scope.WorkspaceId, scope.TaskId);
        await using var source = DatasetSourceAccess.CreateSourceContext(connections);
        await using var tx = await source.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await source.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", token);
        await DatasetSourceAccess.LockSourceScopeAsync(source, access, [scope.TaskId], token);
        await DatasetSourceAccess.VerifyRequesterAsync(source, access, token);
        var auth = await TryReadScopeEpochAsync(source, scope, token) ?? throw Unavailable();
        var result = await action(source, auth.Epoch, auth.HasSnapshot, token);
        await tx.CommitAsync(token);
        return result;
    }

    internal static async Task<(string Epoch, bool HasSnapshot)?> TryReadScopeEpochAsync(
        TaskTrackerDbContext source, KnowledgeScope scope, CancellationToken ct, bool includeParticipation = false)
    {
        var task = await new EfTaskMlDatasetDal(source).AuthorizedTasks(scope.RequesterUserId, scope.WorkspaceId)
            .Where(t => t.Id == scope.TaskId && t.DeletedAt == null)
            .Select(t => new
            {
                t.MlConsentGrantedAt, t.WorkspaceId, t.OwnerId,
                Member = t.WorkspaceId == null ? null : t.Workspace!.Members
                    .Where(m => m.UserId == scope.RequesterUserId && m.IsActive)
                    .Select(m => new { m.Id, m.JoinedAt }).SingleOrDefault(),
                Share = t.WorkspaceId != null || t.OwnerId == scope.RequesterUserId ? null : t.TaskShares
                    .Where(s => s.SharedWithUserId == scope.RequesterUserId)
                    .Select(s => new { s.Id, s.SharedAt }).SingleOrDefault(),
                HasSnapshot = source.TaskPlanningSnapshots.Any(s => s.TaskRequestId == t.Id)
            })
            .SingleOrDefaultAsync(ct);
        if (task?.MlConsentGrantedAt is not DateTime grant)
            return null;

        if (await CanonicalConsentEligibility.HasWorkingAccessEpochSchemaAsync(source, ct))
        {
            var epochs = await source.TaskWorkingAccessEpochs
                .AsNoTracking()
                .Where(e => e.TaskRequestId == scope.TaskId)
                .OrderBy(e => e.EpochSequence)
                .ThenBy(e => e.Id)
                .ToListAsync(ct);

            var latestCollabByUser = await source.TaskCollaborativeMlConsentEvents
                .AsNoTracking()
                .Where(e => e.TaskRequestId == scope.TaskId)
                .OrderBy(e => e.Id)
                .GroupBy(e => e.ActorUserId)
                .ToDictionaryAsync(g => g.Key, g => g.OrderBy(x => x.Id).Last(), ct);

            var hasContributors = await new EfTaskMlDatasetDal(source)
                .GetTaskContributors(scope.TaskId, task.OwnerId)
                .AnyAsync(ct);

            foreach (var group in epochs.GroupBy(e => e.UserId))
            {
                latestCollabByUser.TryGetValue(group.Key, out var latestCollab);
                var status = CanonicalConsentEligibility.EvaluateUserWorkingAccessEpoch(
                    group.ToList(),
                    isOwner: group.Key == task.OwnerId,
                    ownerGrantedAtUtc: grant,
                    latestCollaborative: latestCollab,
                    requireCollaborativeConsent: hasContributors);
                if (status is WorkingAccessEpochStatus.WorkingAccessClosed or WorkingAccessEpochStatus.MissingFreshConsent)
                    return null;
            }
        }

        var taskEpoch = await DatasetSourceAccess.ReadConsentEpochAsync(source, scope.TaskId, grant, ct, includeParticipation);
        var epoch = CreationDelayJson.Digest(new { taskEpoch, task.WorkspaceId, task.OwnerId, task.Member, task.Share });
        return (epoch, task.HasSnapshot);
    }

    internal async Task<CheckpointEvent[]> SelectAuthorizedEventsAsync(TaskTrackerDbContext source,
        CheckpointEvent[] events, CancellationToken ct) =>
        await SelectAuthorizedAsync(source, events, ct);

    internal static async Task<(DateTime CutoffUtc, ILookup<int, CheckpointEvent> EventsByTask)> ObserveTasksInTransactionAsync(
        NpgsqlTransaction tx, int[] taskIds, int maxTotalEvents, CancellationToken ct)
    {
        if (taskIds.Length == 0)
            return (DateTime.UtcNow, Array.Empty<(int TaskId, CheckpointEvent Item)>().ToLookup(x => x.TaskId, x => x.Item));

        await using var command = new NpgsqlCommand($"""
            WITH observation AS MATERIALIZED (SELECT clock_timestamp() AS cutoff)
            SELECT observation.cutoff, seen.*
            FROM observation LEFT JOIN LATERAL (
                SELECT e.source_task_id, {EvidenceColumns}
                FROM analytics.events e JOIN analytics.event_receipts r USING (event_id)
                LEFT JOIN analytics.event_availability availability USING (event_id)
                WHERE e.source_task_id = ANY(@tasks) AND e.source_type <> ALL(@control)
                  AND e.event_type NOT IN ('task.activity.TaskDeleted', 'task.activity.ParticipantRemoved')
                LIMIT @limit
            ) seen ON TRUE
            """, tx.Connection, tx);
        command.Parameters.AddWithValue("tasks", taskIds);
        command.Parameters.AddWithValue("control", ControlSources);
        command.Parameters.AddWithValue("limit", maxTotalEvents + 1);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<(int TaskId, CheckpointEvent Item)>();
        DateTime cutoff = default;
        while (await reader.ReadAsync(ct))
        {
            cutoff = reader.GetDateTime(0);
            if (!await reader.IsDBNullAsync(1, ct))
            {
                var taskId = reader.GetInt32(1);
                rows.Add((taskId, ReadEvidence(reader, taskId, cutoff, 2)));
            }
        }
        if (rows.Count > maxTotalEvents)
            throw new InvalidOperationException("Dataset Analytics history exceeded its event limit.");
        foreach (var group in rows.GroupBy(x => x.TaskId))
            _ = ValidateEventSet(group.Select(x => x.Item).ToList());
        return (cutoff, rows.ToLookup(x => x.TaskId, x => x.Item));
    }

    internal static Task InsertAvailabilityBatchAsync(NpgsqlTransaction tx, Guid[] ids, DateTime cutoff, CancellationToken ct) =>
        InsertAvailabilityAsync(tx, ids, cutoff, ct);

    internal static Task<KnowledgeCheckpoint> InsertCheckpointInTransactionAsync(NpgsqlTransaction tx,
        KnowledgeCheckpoint checkpoint, Guid[] ids, CancellationToken ct) =>
        InsertCheckpointAsync(tx, checkpoint, ids, ct);

    internal static Task<KnowledgeCheckpoint?> ReadCheckpointInTransactionAsync(NpgsqlTransaction tx,
        KnowledgeScope scope, Guid id, CancellationToken ct) =>
        ReadCheckpointAsync(tx, scope, id, ct);

    internal static Guid[] SortedEventIds(CheckpointEvent[] events) => EventIds(events);

    internal static string ComputeCheckpointContentDigest(CheckpointEvent[] events) => ContentDigest(events);

    private async Task<CheckpointEvent[]> SelectAuthorizedAsync(TaskTrackerDbContext source,
        CheckpointEvent[] events, CancellationToken ct)
    {
        if (events.Length == 0) return [];
        var verdicts = await consent.EvaluateBatchAsync(source, events.Select(e => e.Event).ToArray(), ct,
            prefetchParticipants: true);
        return events.Where((_, i) => verdicts[i].Verdict == ConsentVerdict.Authorized).ToArray();
    }

    private const string EvidenceColumns = """
        e.event_id, e.event_type, e.schema_version, e.aggregate_type, e.aggregate_id,
        e.occurred_at_utc, e.correlation_id, e.causation_id, e.source_sequence_no, e.source_type, e.source_key,
        e.payload::text, availability.available_at_utc,
        r.disposition = 'delivered' AND r.source_sequence_no = e.source_sequence_no,
        EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
            AND o.object_type = 'task' AND o.object_id = e.source_task_id AND o.qualifier = 'scope') AND
        (e.aggregate_type <> 'subtask' OR EXISTS (SELECT 1 FROM analytics.event_objects o WHERE o.event_id = e.event_id
            AND o.object_type = 'subtask' AND o.object_id = e.aggregate_id AND o.qualifier = 'subject'))
        """;

    private static async Task<(DateTime CutoffUtc, CheckpointEvent[] Events)> ObserveAsync(
        NpgsqlTransaction tx, int taskId, CancellationToken ct)
    {
        // The read's MVCC snapshot exists before the clock is sampled. Successful rows therefore
        // carry a conservative post-commit observation, including rows inserted before this migration.
        await using var command = new NpgsqlCommand($"""
            WITH observation AS MATERIALIZED (SELECT clock_timestamp() AS cutoff)
            SELECT observation.cutoff, seen.*
            FROM observation LEFT JOIN LATERAL (
                SELECT {EvidenceColumns}
                FROM analytics.events e JOIN analytics.event_receipts r USING (event_id)
                LEFT JOIN analytics.event_availability availability USING (event_id)
                WHERE e.source_task_id = @task AND e.source_type <> ALL(@control)
                  AND e.event_type NOT IN ('task.activity.TaskDeleted', 'task.activity.ParticipantRemoved')
                LIMIT @limit
            ) seen ON TRUE
            """, tx.Connection, tx);
        command.Parameters.AddWithValue("task", taskId);
        command.Parameters.AddWithValue("control", ControlSources);
        command.Parameters.AddWithValue("limit", MaxEvents + 1);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var events = new List<CheckpointEvent>();
        DateTime cutoff = default;
        while (await reader.ReadAsync(ct))
        {
            cutoff = reader.GetDateTime(0);
            if (!await reader.IsDBNullAsync(1, ct))
                events.Add(ReadEvidence(reader, taskId, cutoff, 1));
        }
        return (cutoff, ValidateEventSet(events));
    }

    private static async Task<CheckpointEvent[]> ReadMembersAsync(NpgsqlTransaction tx,
        KnowledgeCheckpoint checkpoint, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"""
            SELECT {EvidenceColumns}
            FROM analytics.knowledge_checkpoint_events m
            JOIN analytics.events e USING (event_id)
            JOIN analytics.event_availability availability USING (event_id)
            JOIN analytics.event_receipts r USING (event_id)
            WHERE m.checkpoint_id = @id AND e.source_task_id = @task AND availability.available_at_utc <= @cutoff
            LIMIT @limit
            """, tx.Connection, tx);
        command.Parameters.AddWithValue("id", checkpoint.CheckpointId);
        command.Parameters.AddWithValue("task", checkpoint.Scope.TaskId);
        command.Parameters.AddWithValue("cutoff", checkpoint.KnowledgeCutoffUtc);
        command.Parameters.AddWithValue("limit", MaxEvents + 1);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var events = new List<CheckpointEvent>();
        while (await reader.ReadAsync(ct))
            events.Add(ReadEvidence(reader, checkpoint.Scope.TaskId, checkpoint.KnowledgeCutoffUtc, 0));
        return ValidateEventSet(events);
    }

    private static CheckpointEvent ReadEvidence(NpgsqlDataReader reader, int taskId, DateTime cutoff, int start)
    {
        if (!reader.GetBoolean(start + 13) || !reader.GetBoolean(start + 14))
            throw Unavailable();
        var available = reader.IsDBNull(start + 12) ? cutoff : reader.GetDateTime(start + 12);
        var envelope = new ClaimedEvent(reader.GetInt64(start + 8), reader.GetGuid(start), reader.GetString(start + 1),
            reader.GetInt32(start + 2), reader.GetString(start + 3), reader.GetInt32(start + 4), reader.GetDateTime(start + 5),
            reader.GetGuid(start + 6), reader.GetGuid(start + 7), reader.GetString(start + 9), reader.GetString(start + 10),
            reader.GetString(start + 11), Guid.Empty, Guid.Empty, 0);
        var safe = SafeEvent.Parse(envelope);
        if (available > cutoff || safe.TaskId != taskId || safe.IsWorkspace || envelope.IsPriorityPurge ||
            envelope.CorrelationId == Guid.Empty ||
            ControlSources.Contains(envelope.SourceType))
            throw Unavailable();
        return new(safe, available);
    }

    private static CheckpointEvent[] ValidateEventSet(List<CheckpointEvent> events)
    {
        if (events.Count > MaxEvents)
            throw new InvalidOperationException("The task exceeds the checkpoint limit of 10,000 events.");
        var unique = events.Distinct().ToArray();
        if (unique.Select(e => e.Event.Envelope.EventId).Distinct().Count() != unique.Length)
            throw Unavailable();
        return unique;
    }

    private static async Task InsertAvailabilityAsync(NpgsqlTransaction tx, Guid[] ids, DateTime cutoff, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO analytics.event_availability (event_id, available_at_utc)
            SELECT id, @cutoff FROM unnest(@ids) AS ids(id)
            ON CONFLICT (event_id) DO NOTHING
            """, tx.Connection, tx);
        command.Parameters.AddWithValue("ids", ids);
        command.Parameters.AddWithValue("cutoff", cutoff);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<KnowledgeCheckpoint> InsertCheckpointAsync(NpgsqlTransaction tx,
        KnowledgeCheckpoint checkpoint, Guid[] ids, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            WITH checkpoint AS (
                INSERT INTO analytics.knowledge_checkpoints (checkpoint_id, knowledge_cutoff_utc, requester_user_id, source_task_id,
                    workspace_id, consent_epoch_sha256, event_set_sha256, content_sha256, event_count,
                    event_schema_version, projection_version, has_source_task_snapshot)
                VALUES (@id, @cutoff, @user, @task, @workspace, @epoch, @set, @content, @count, @schema, @projection, @has_snapshot)
                RETURNING checkpoint_id, created_at_utc
            ), membership AS (
                INSERT INTO analytics.knowledge_checkpoint_events (checkpoint_id, event_id)
                SELECT checkpoint.checkpoint_id, ids.id FROM checkpoint CROSS JOIN unnest(@ids) AS ids(id)
            )
            SELECT created_at_utc FROM checkpoint
            """, tx.Connection, tx);
        AddScopeParameters(command, checkpoint.Scope, checkpoint.CheckpointId);
        command.Parameters.AddWithValue("cutoff", checkpoint.KnowledgeCutoffUtc);
        command.Parameters.AddWithValue("epoch", checkpoint.ConsentEpochSha256);
        command.Parameters.AddWithValue("set", checkpoint.EventSetSha256);
        command.Parameters.AddWithValue("content", checkpoint.ContentSha256);
        command.Parameters.AddWithValue("count", checkpoint.EventCount);
        command.Parameters.AddWithValue("schema", checkpoint.EventSchemaVersion);
        command.Parameters.AddWithValue("projection", checkpoint.ProjectionVersion);
        command.Parameters.AddWithValue("has_snapshot", checkpoint.HasSourceTaskSnapshot);
        command.Parameters.AddWithValue("ids", ids);
        var createdAt = (DateTime)(await command.ExecuteScalarAsync(ct))!;
        return checkpoint with { CreatedAtUtc = createdAt };
    }

    private static async Task<KnowledgeCheckpoint?> ReadCheckpointAsync(NpgsqlTransaction tx, KnowledgeScope scope,
        Guid id, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT created_at_utc, knowledge_cutoff_utc, consent_epoch_sha256, event_set_sha256, content_sha256, event_count,
                event_schema_version, projection_version, has_source_task_snapshot
            FROM analytics.knowledge_checkpoints
            WHERE checkpoint_id = @id AND source_task_id = @task AND requester_user_id = @user
              AND workspace_id IS NOT DISTINCT FROM @workspace
            """, tx.Connection, tx);
        AddScopeParameters(command, scope, id);
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct)
            ? new(id, row.GetDateTime(0), row.GetDateTime(1), scope, row.GetString(2), row.GetString(3),
                row.GetString(4), row.GetInt32(5), row.GetInt32(6), row.GetInt32(7), row.GetBoolean(8))
            : null;
    }

    private static void AddScopeParameters(NpgsqlCommand command, KnowledgeScope scope, Guid id)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("task", scope.TaskId);
        command.Parameters.AddWithValue("user", scope.RequesterUserId);
        command.Parameters.AddWithValue("workspace", NpgsqlTypes.NpgsqlDbType.Integer, (object?)scope.WorkspaceId ?? DBNull.Value);
    }

    private static Guid[] EventIds(CheckpointEvent[] events) =>
        events.Select(e => e.Event.Envelope.EventId).Order().ToArray();

    private static string ContentDigest(CheckpointEvent[] events) =>
        CreationDelayJson.Digest(events.OrderBy(e => e.Event.Envelope.EventId));

    private static InvalidOperationException Unavailable() =>
        new("The knowledge checkpoint or its event evidence is unavailable in this scope.");
}
