using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace TaskTracker.Analytics.Worker;

public enum DeliveryOutcome { Delivered, Duplicate, Suppressed, AwaitingConsent, Revoked }

public sealed record DeliveryResult(DeliveryOutcome Outcome, int TaskId = 0, long ObservedTransitions = 0);

public sealed class AnalyticsStore(WorkerConnections connections)
{
    private readonly SemaphoreSlim schemaGate = new(1);
    private volatile bool schemaVerified;

    public async Task<DeliveryOutcome> DeliverAsync(SafeEvent item, Func<CancellationToken, Task<bool>> authorize,
        CancellationToken ct) =>
        (await DeliverWithEvaluationAsync(item, async token =>
            await authorize(token) ? new(ConsentVerdict.Authorized) : new(ConsentVerdict.InvalidateTask), ct)).Outcome;

    public async Task<DeliveryResult> DeliverWithEvaluationAsync(SafeEvent item,
        Func<CancellationToken, Task<ConsentEvaluation>> evaluate, CancellationToken ct) =>
        (await DeliverBatchAsync([item], async token => [await evaluate(token)], ct))[0];

    internal async Task<DeliveryResult[]> DeliverBatchAsync(IReadOnlyList<SafeEvent> items,
        Func<CancellationToken, Task<ConsentEvaluation[]>> evaluate, CancellationToken ct)
    {
        var taskId = items[0].TaskId;
        try
        {
            await using var connection = await OpenTargetAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await LockTaskAsync(transaction, taskId, ct);

            // A fresh source snapshot per task group runs while the target purge lock is held.
            // Mark source failures before leaving this callback so a source outage doesn't trip the target circuit.
            ConsentEvaluation[] evaluations;
            try { evaluations = await evaluate(ct); }
            catch (NpgsqlException ex) { throw new SourceConsentUnavailableException(ex); }

            var results = new DeliveryResult[items.Count];
            var toWrite = new List<int>(items.Count);
            var invalidated = evaluations.Any(x => x.Verdict == ConsentVerdict.InvalidateTask);
            if (invalidated) await DeleteTaskEventsAsync(transaction, taskId, ct);
            for (var i = 0; i < items.Count; i++)
            {
                var evaluation = evaluations[i];
                if (evaluation.Verdict == ConsentVerdict.AwaitingConsent)
                    results[i] = new(DeliveryOutcome.AwaitingConsent, taskId, evaluation.ObservedTransitions);
                else if (invalidated)
                    results[i] = new(DeliveryOutcome.Suppressed, taskId);
                else
                    toWrite.Add(i);
            }

            if (toWrite.Count > 0)
            {
                var outcomes = await WriteAsync(transaction, taskId, items, evaluations, toWrite, ct);
                foreach (var i in toWrite)
                    results[i] = new(outcomes[items[i].Envelope.EventId], taskId);
            }
            await transaction.CommitAsync(ct);
            return results;
        }
        catch (Exception ex) when (TargetUnavailableException.IsConnectionFailure(ex))
        {
            schemaVerified = false;
            throw new TargetUnavailableException(ex);
        }
        catch (PostgresException ex) when (TargetSchemaException.IsSchemaFailure(ex))
        {
            schemaVerified = false;
            throw new TargetSchemaException(ex);
        }
    }

    private static async Task<Dictionary<Guid, DeliveryOutcome>> WriteAsync(NpgsqlTransaction transaction, int taskId,
        IReadOnlyList<SafeEvent> items, ConsentEvaluation[] evaluations, List<int> indices, CancellationToken ct)
    {
        var rows = indices.Select(i => new
        {
            event_id = items[i].Envelope.EventId,
            event_type = items[i].Envelope.EventType,
            schema_version = items[i].Envelope.SchemaVersion,
            aggregate_type = items[i].Envelope.AggregateType,
            aggregate_id = items[i].Envelope.AggregateId,
            occurred_at_utc = items[i].Envelope.OccurredAtUtc,
            correlation_id = items[i].Envelope.CorrelationId,
            causation_id = items[i].Envelope.CausationId,
            source_sequence_no = items[i].Envelope.SequenceNo,
            source_type = items[i].Envelope.SourceType,
            source_key = items[i].Envelope.SourceKey,
            payload = JsonSerializer.Deserialize<JsonElement>(items[i].Payload),
            authorized = evaluations[i].Verdict == ConsentVerdict.Authorized
        });
        await using var command = new NpgsqlCommand("""
            WITH batch AS (
                SELECT * FROM jsonb_to_recordset(@batch) AS b(event_id uuid, event_type text, schema_version integer,
                    aggregate_type text, aggregate_id integer, occurred_at_utc timestamptz, correlation_id uuid,
                    causation_id uuid, source_sequence_no bigint, source_type text, source_key text, payload jsonb, authorized boolean)
            ), prior_purge AS (
                SELECT source_sequence_no FROM analytics.event_receipts
                WHERE disposition = 'revoked' AND revoked_task_id = @task_id
                ORDER BY source_sequence_no DESC LIMIT 1
            ), eligible AS (
                SELECT batch.*, receipts.event_id IS NOT NULL AS duplicate,
                    authorized AND batch.source_sequence_no > COALESCE((SELECT source_sequence_no FROM prior_purge), 0) AS allowed
                FROM batch LEFT JOIN analytics.event_receipts receipts USING (event_id)
            ), received AS (
                INSERT INTO analytics.event_receipts (event_id, disposition, source_sequence_no)
                SELECT event_id, 'delivered', source_sequence_no FROM eligible WHERE allowed AND NOT duplicate
                ON CONFLICT (event_id) DO NOTHING RETURNING event_id
            ), events AS (
                INSERT INTO analytics.events (event_id, event_type, schema_version, aggregate_type, aggregate_id,
                    occurred_at_utc, correlation_id, causation_id, source_task_id, source_sequence_no, source_type, source_key, payload)
                SELECT e.event_id, event_type, schema_version, aggregate_type, aggregate_id, occurred_at_utc, correlation_id,
                    causation_id, @task_id, source_sequence_no, source_type, source_key, payload
                FROM eligible e JOIN received USING (event_id)
                RETURNING event_id, aggregate_type, aggregate_id
            ), objects AS (
                INSERT INTO analytics.event_objects (event_id, object_type, object_id, qualifier)
                SELECT event_id, 'task', @task_id, 'scope' FROM events
                UNION ALL
                SELECT event_id, 'subtask', aggregate_id, 'subject' FROM events WHERE aggregate_type = 'subtask'
                UNION ALL
                SELECT e.event_id, 'assignment', (el.payload ->> 'assignmentId')::integer, 'participation'
                FROM events e
                JOIN eligible el USING (event_id)
                WHERE (el.payload ->> 'assignmentId') ~ '^[1-9][0-9]*$'
            )
            SELECT e.event_id, CASE WHEN events.event_id IS NOT NULL THEN @delivered
                WHEN duplicate OR allowed THEN @duplicate ELSE @suppressed END
            FROM eligible e LEFT JOIN events USING (event_id)
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("batch", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(rows));
        command.Parameters.AddWithValue("task_id", taskId);
        command.Parameters.AddWithValue("delivered", (int)DeliveryOutcome.Delivered);
        command.Parameters.AddWithValue("duplicate", (int)DeliveryOutcome.Duplicate);
        command.Parameters.AddWithValue("suppressed", (int)DeliveryOutcome.Suppressed);
        var outcomes = new Dictionary<Guid, DeliveryOutcome>(indices.Count);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            outcomes.Add(reader.GetGuid(0), (DeliveryOutcome)reader.GetInt32(1));
        return outcomes;
    }

    public async Task<DeliveryOutcome> RevokeParticipationAsync(SafeEvent item, int assignmentId,
        int[] linkedSubmissionIds, CancellationToken ct)
    {
        try
        {
            await using var connection = await OpenTargetAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await LockTaskAsync(transaction, item.TaskId, ct);
            await using var receiptCmd = new NpgsqlCommand("""
                INSERT INTO analytics.event_receipts (event_id, disposition, source_sequence_no)
                VALUES (@event_id, 'delivered', @sequence) ON CONFLICT (event_id) DO NOTHING
                """, connection, transaction);
            receiptCmd.Parameters.AddWithValue("event_id", item.Envelope.EventId);
            receiptCmd.Parameters.AddWithValue("sequence", item.Envelope.SequenceNo);
            var inserted = await receiptCmd.ExecuteNonQueryAsync(ct) == 1;
            if (inserted)
            {
                await using var deleteCmd = new NpgsqlCommand("""
                    DELETE FROM analytics.events e
                    WHERE e.source_task_id = @task_id
                      AND e.source_sequence_no <= @through
                      AND (
                          e.payload ->> 'assignmentId' = @assignment_id_text
                          OR EXISTS (
                              SELECT 1 FROM analytics.event_objects o
                              WHERE o.event_id = e.event_id
                                AND o.object_type = 'assignment'
                                AND o.object_id = @assignment_id
                          )
                          OR (
                              cardinality(@submission_ids) > 0
                              AND e.source_type = 'TaskAttachments'
                              AND (e.payload ->> 'subTaskSubmissionId') ~ '^[1-9][0-9]*$'
                              AND (e.payload ->> 'subTaskSubmissionId')::integer = ANY(@submission_ids)
                          )
                      )
                    """, connection, transaction);
                deleteCmd.Parameters.AddWithValue("task_id", item.TaskId);
                deleteCmd.Parameters.AddWithValue("through", item.Envelope.SequenceNo);
                deleteCmd.Parameters.AddWithValue("assignment_id", assignmentId);
                deleteCmd.Parameters.AddWithValue("assignment_id_text", assignmentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                deleteCmd.Parameters.AddWithValue("submission_ids", linkedSubmissionIds);
                await deleteCmd.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return inserted ? DeliveryOutcome.Revoked : DeliveryOutcome.Duplicate;
        }
        catch (Exception ex) when (TargetUnavailableException.IsConnectionFailure(ex))
        {
            schemaVerified = false;
            throw new TargetUnavailableException(ex);
        }
        catch (PostgresException ex) when (TargetSchemaException.IsSchemaFailure(ex))
        {
            schemaVerified = false;
            throw new TargetSchemaException(ex);
        }
    }

    public async Task<DeliveryOutcome> RevokeAsync(SafeEvent item, CancellationToken ct)
    {
        try
        {
            await using var connection = await OpenTargetAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await LockTaskAsync(transaction, item.TaskId, ct);
            await using var command = new NpgsqlCommand("""
                INSERT INTO analytics.event_receipts (event_id, disposition, revoked_task_id, source_sequence_no)
                VALUES (@event_id, 'revoked', @task_id, @sequence) ON CONFLICT (event_id) DO NOTHING
                """, connection, transaction);
            command.Parameters.AddWithValue("event_id", item.Envelope.EventId);
            command.Parameters.AddWithValue("task_id", item.TaskId);
            command.Parameters.AddWithValue("sequence", item.Envelope.SequenceNo);
            var inserted = await command.ExecuteNonQueryAsync(ct) == 1;
            if (inserted) await DeleteTaskEventsAsync(transaction, item.TaskId, ct, item.Envelope.SequenceNo);
            await transaction.CommitAsync(ct);
            return inserted ? DeliveryOutcome.Revoked : DeliveryOutcome.Duplicate;
        }
        catch (Exception ex) when (TargetUnavailableException.IsConnectionFailure(ex))
        {
            schemaVerified = false;
            throw new TargetUnavailableException(ex);
        }
        catch (PostgresException ex) when (TargetSchemaException.IsSchemaFailure(ex))
        {
            schemaVerified = false;
            throw new TargetSchemaException(ex);
        }
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        await using var connection = await connections.Target.OpenConnectionAsync(ct);
        await VerifyAsync(connection, ct);
        schemaVerified = true;
    }

    private async Task<NpgsqlConnection> OpenTargetAsync(CancellationToken ct)
    {
        NpgsqlConnection connection;
        try { connection = await connections.Target.OpenConnectionAsync(ct); }
        catch (NpgsqlException ex) when (TargetUnavailableException.IsConnectionFailure(ex) ||
            ex is not PostgresException && ex.IsTransient)
        {
            schemaVerified = false;
            throw new TargetUnavailableException(ex);
        }
        if (schemaVerified) return connection;
        try
        {
            await schemaGate.WaitAsync(ct);
            try
            {
                if (!schemaVerified)
                {
                    await VerifyAsync(connection, ct);
                    schemaVerified = true;
                }
            }
            finally { schemaGate.Release(); }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task VerifyAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            WITH relations AS (
                SELECT to_regclass('analytics.event_receipts') AS receipts, to_regclass('analytics.events') AS events,
                    to_regclass('analytics.event_objects') AS objects
            ), expected AS (
                SELECT receipts AS relation, ARRAY['event_id', 'disposition', 'source_sequence_no', 'revoked_task_id'] AS columns FROM relations
                UNION ALL
                SELECT events, ARRAY['event_id', 'event_type', 'schema_version', 'aggregate_type', 'aggregate_id', 'occurred_at_utc',
                    'correlation_id', 'causation_id', 'source_task_id', 'source_sequence_no', 'source_type', 'source_key', 'payload'] FROM relations
                UNION ALL
                SELECT objects, ARRAY['event_id', 'object_type', 'object_id', 'qualifier'] FROM relations
            )
            SELECT to_regclass('public."AnalyticsOutboxMessages"') IS NULL AND to_regclass('public."TaskRequests"') IS NULL
                AND has_schema_privilege(to_regnamespace('analytics'), 'USAGE')
                AND has_table_privilege(receipts, 'SELECT') AND has_table_privilege(receipts, 'INSERT')
                AND has_table_privilege(events, 'SELECT') AND has_table_privilege(events, 'INSERT') AND has_table_privilege(events, 'DELETE')
                AND has_table_privilege(objects, 'INSERT')
                AND NOT EXISTS (
                    SELECT 1 FROM expected e CROSS JOIN unnest(e.columns) AS col(name)
                    WHERE NOT EXISTS (
                        SELECT 1 FROM pg_catalog.pg_attribute a WHERE a.attrelid = e.relation
                            AND a.attname = col.name AND a.attnum > 0 AND NOT a.attisdropped
                    )
                )
            FROM relations
            """, connection);
        if (await command.ExecuteScalarAsync(ct) is not true)
            throw new TargetSchemaException();
    }

    internal static async Task LockTaskAsync(NpgsqlTransaction transaction, int taskId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1413567553, @task_id)",
            transaction.Connection, transaction);
        command.Parameters.AddWithValue("task_id", taskId);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task DeleteTaskEventsAsync(NpgsqlTransaction transaction, int taskId, CancellationToken ct,
        long throughSequence = long.MaxValue)
    {
        await using var command = new NpgsqlCommand("""
            DELETE FROM analytics.events WHERE source_task_id = @task_id AND source_sequence_no <= @through
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("task_id", taskId);
        command.Parameters.AddWithValue("through", throughSequence);
        await command.ExecuteNonQueryAsync(ct);
    }
}

internal sealed class SourceConsentUnavailableException(NpgsqlException cause) : Exception("Source consent query failed.", cause);
