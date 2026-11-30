using Npgsql;
using NpgsqlTypes;

namespace TaskTracker.Analytics.Worker;

public enum DeliveryOutcome { Delivered, Duplicate, Suppressed, AwaitingConsent, Revoked }

public sealed record DeliveryResult(DeliveryOutcome Outcome, int TaskId = 0, long ObservedTransitions = 0);

public sealed class AnalyticsStore(WorkerConnections connections)
{
    public Task<DeliveryOutcome> DeliverAsync(SafeEvent item, Func<CancellationToken, Task<bool>> authorize,
        CancellationToken ct) =>
        DeliverWithEvaluationAsync(item, async token =>
            await authorize(token) ? new(ConsentVerdict.Authorized) : new(ConsentVerdict.InvalidateTask), ct)
            .ContinueWith(static t => t.GetAwaiter().GetResult().Outcome, TaskContinuationOptions.ExecuteSynchronously);

    public async Task<DeliveryResult> DeliverWithEvaluationAsync(SafeEvent item,
        Func<CancellationToken, Task<ConsentEvaluation>> evaluate, CancellationToken ct)
    {
        await using var connection = await OpenTargetAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await LockTaskAsync(transaction, item.TaskId, ct);

        // The source read closes its snapshot before we issue any target writes. The target lock orders
        // this authorization and insert against purges of the same task, including across worker instances.
        var evaluation = await evaluate(ct);
        if (evaluation.Verdict == ConsentVerdict.InvalidateTask)
        {
            await DeleteTaskEventsAsync(transaction, item.TaskId, ct);
            await transaction.CommitAsync(ct);
            return new(DeliveryOutcome.Suppressed, item.TaskId, evaluation.ObservedTransitions);
        }

        if (evaluation.Verdict == ConsentVerdict.AwaitingConsent)
        {
            await transaction.CommitAsync(ct);
            return new(DeliveryOutcome.AwaitingConsent, item.TaskId, evaluation.ObservedTransitions);
        }

        // Preserve idempotent Duplicate status for events that already hold a durable target receipt.
        if (await HasReceiptAsync(transaction, item.Envelope.EventId, ct))
        {
            await transaction.CommitAsync(ct);
            return new(DeliveryOutcome.Duplicate, item.TaskId, evaluation.ObservedTransitions);
        }

        if (evaluation.Verdict == ConsentVerdict.SuppressEventOnly ||
            await IsBeforeTargetRevocationAsync(transaction, item.TaskId, item.Envelope.SequenceNo, ct))
        {
            await transaction.CommitAsync(ct);
            return new(DeliveryOutcome.Suppressed, item.TaskId, evaluation.ObservedTransitions);
        }

        var envelope = item.Envelope;
        await using var command = new NpgsqlCommand("""
            WITH received AS (
                INSERT INTO analytics.event_receipts (event_id, disposition, source_sequence_no)
                VALUES (@event_id, 'delivered', @sequence)
                ON CONFLICT (event_id) DO NOTHING RETURNING event_id
            )
            INSERT INTO analytics.events (event_id, event_type, schema_version, aggregate_type, aggregate_id,
                occurred_at_utc, correlation_id, causation_id, source_task_id, source_sequence_no, source_type, source_key, payload)
            SELECT event_id, @event_type, @schema, @aggregate_type, @aggregate_id, @occurred, @correlation, @causation,
                @task_id, @sequence, @source_type, @source_key, @payload FROM received
            """, connection, transaction);
        command.Parameters.AddWithValue("event_id", envelope.EventId);
        command.Parameters.AddWithValue("event_type", envelope.EventType);
        command.Parameters.AddWithValue("schema", envelope.SchemaVersion);
        command.Parameters.AddWithValue("aggregate_type", envelope.AggregateType);
        command.Parameters.AddWithValue("aggregate_id", envelope.AggregateId);
        command.Parameters.AddWithValue("occurred", envelope.OccurredAtUtc);
        command.Parameters.AddWithValue("correlation", envelope.CorrelationId);
        command.Parameters.AddWithValue("causation", envelope.CausationId);
        command.Parameters.AddWithValue("task_id", item.TaskId);
        command.Parameters.AddWithValue("sequence", envelope.SequenceNo);
        command.Parameters.AddWithValue("source_type", envelope.SourceType);
        command.Parameters.AddWithValue("source_key", envelope.SourceKey);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, item.Payload);
        var inserted = await command.ExecuteNonQueryAsync(ct) == 1;
        if (inserted)
        {
            await using var objects = new NpgsqlCommand("""
                INSERT INTO analytics.event_objects (event_id, object_type, object_id, qualifier)
                SELECT @event_id, 'task', @task_id, 'scope'
                UNION ALL SELECT @event_id, 'subtask', @aggregate_id, 'subject' WHERE @aggregate_type = 'subtask'
                """, connection, transaction);
            objects.Parameters.AddWithValue("event_id", envelope.EventId);
            objects.Parameters.AddWithValue("task_id", item.TaskId);
            objects.Parameters.AddWithValue("aggregate_id", envelope.AggregateId);
            objects.Parameters.AddWithValue("aggregate_type", envelope.AggregateType);
            await objects.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return new(inserted ? DeliveryOutcome.Delivered : DeliveryOutcome.Duplicate,
            item.TaskId, evaluation.ObservedTransitions);
    }

    public async Task<DeliveryOutcome> RevokeAsync(SafeEvent item, CancellationToken ct)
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

    public async Task CheckAsync(CancellationToken ct)
    {
        await using var connection = await OpenTargetAsync(ct);
    }

    private async Task<NpgsqlConnection> OpenTargetAsync(CancellationToken ct)
    {
        var connection = await connections.Target.OpenConnectionAsync(ct);
        try
        {
            await using var check = new NpgsqlCommand("""
                SELECT to_regclass('public."AnalyticsOutboxMessages"') IS NULL AND to_regclass('public."TaskRequests"') IS NULL
                    AND to_regclass('analytics.event_receipts') IS NOT NULL AND to_regclass('analytics.events') IS NOT NULL
                    AND to_regclass('analytics.event_objects') IS NOT NULL
                """, connection);
            if (await check.ExecuteScalarAsync(ct) is not true)
                throw new InvalidOperationException("The analytics database is not configured.");
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task<bool> HasReceiptAsync(NpgsqlTransaction transaction, Guid eventId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM analytics.event_receipts WHERE event_id = @event_id)",
            transaction.Connection, transaction);
        command.Parameters.AddWithValue("event_id", eventId);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private static async Task<bool> IsBeforeTargetRevocationAsync(NpgsqlTransaction transaction, int taskId,
        long sequenceNo, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM analytics.event_receipts
                WHERE disposition = 'revoked' AND revoked_task_id = @task_id AND source_sequence_no >= @sequence
            )
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue("task_id", taskId);
        command.Parameters.AddWithValue("sequence", sequenceNo);
        return await command.ExecuteScalarAsync(ct) is true;
    }

    private static async Task LockTaskAsync(NpgsqlTransaction transaction, int taskId, CancellationToken ct)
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
            """,
            transaction.Connection, transaction);
        command.Parameters.AddWithValue("task_id", taskId);
        command.Parameters.AddWithValue("through", throughSequence);
        await command.ExecuteNonQueryAsync(ct);
    }
}
