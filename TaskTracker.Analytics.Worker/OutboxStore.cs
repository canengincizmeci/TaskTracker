using Microsoft.Extensions.Options;
using Npgsql;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Analytics.Worker;

public sealed record ClaimedEvent(long SequenceNo, Guid EventId, string EventType, int SchemaVersion,
    string AggregateType, int AggregateId, DateTime OccurredAtUtc, Guid CorrelationId, Guid CausationId,
    string SourceType, string SourceKey, string Payload, Guid LeaseOwner, Guid LeaseToken, int AttemptCount)
{
    public const string OwnerGranted = "task.ml_consent.granted";
    public const string OwnerRevoked = "task.ml_consent.revoked";
    public const string CollaborativeGranted = "task.collaborative_ml_consent.granted";
    public const string CollaborativeRevoked = "task.collaborative_ml_consent.revoked";
    public const string ParticipationGranted = "subtask.participation_consent.granted";
    public const string ParticipationRevoked = "subtask.participation_consent.revoked";
    public const string WorkingAccessEpochReset = "task.working_access.epoch_reset";
    public const string WorkingAccessEpochOpened = "task.working_access.epoch_opened";
    public const string ScopeInvalidated = "task.consent_scope.invalidated";
    public const string TaskDeleted = "task.activity.TaskDeleted";
    public const string ParticipantRemoved = "task.activity.ParticipantRemoved";
    public const string InvitationAccepted = "task.activity.InvitationAccepted";
    public const string InvitationRejected = "task.activity.InvitationRejected";
    public const string InvitationCancelled = "task.activity.InvitationCancelled";

    public bool IsRevocation => EventType is OwnerRevoked or CollaborativeRevoked or WorkingAccessEpochReset or ScopeInvalidated or TaskDeleted;
    public bool IsPriorityPurge => IsRevocation || EventType is ParticipantRemoved or ParticipationRevoked;
}

public sealed record Backlog(long Pending, long Processing, long Failed, long PendingRevocations, long FailedRevocations,
    double OldestPendingSeconds, long AwaitingConsent = 0);

public sealed class OutboxStore(WorkerConnections connections, IOptions<WorkerOptions> settings)
{
    private readonly WorkerOptions options = settings.Value;
    internal static readonly string[] PriorityPurgeTypes =
    [
        ClaimedEvent.OwnerRevoked,
        ClaimedEvent.CollaborativeRevoked,
        ClaimedEvent.ParticipationRevoked,
        ClaimedEvent.WorkingAccessEpochReset,
        ClaimedEvent.ScopeInvalidated,
        ClaimedEvent.TaskDeleted,
        ClaimedEvent.ParticipantRemoved
    ];

    internal static readonly string[] ConsentWakeTypes =
    [
        ClaimedEvent.OwnerGranted,
        ClaimedEvent.OwnerRevoked,
        ClaimedEvent.CollaborativeGranted,
        ClaimedEvent.CollaborativeRevoked,
        ClaimedEvent.ParticipationGranted,
        ClaimedEvent.ParticipationRevoked,
        ClaimedEvent.WorkingAccessEpochReset,
        ClaimedEvent.WorkingAccessEpochOpened,
        ClaimedEvent.ScopeInvalidated,
        ClaimedEvent.TaskDeleted,
        ClaimedEvent.ParticipantRemoved,
        ClaimedEvent.InvitationAccepted,
        ClaimedEvent.InvitationRejected,
        ClaimedEvent.InvitationCancelled
    ];

    public async Task<IReadOnlyList<ClaimedEvent>> ClaimAsync(Guid owner, int batchSize, CancellationToken ct)
    {
        // A lost lease has an unknown delivery outcome, even on the last attempt. Reclaim it to check the receipt.
        // Rows in awaiting_consent become claimable immediately when woken to pending, or at their retention deadline.
        // The lock and update run in the same implicit transaction.
        await using var command = connections.Source.CreateCommand("""
            WITH candidates AS (
                SELECT "SequenceNo" FROM public."AnalyticsOutboxMessages"
                WHERE ("ProcessingStatus" IN ('pending', 'awaiting_consent') AND "NextAttemptAtUtc" <= CURRENT_TIMESTAMP) OR
                    ("ProcessingStatus" = 'processing' AND "LeaseExpiresAtUtc" <= CURRENT_TIMESTAMP)
                ORDER BY ("EventType" = ANY(@revocations)) DESC, "IsPriority" DESC, "SequenceNo"
                LIMIT @batch FOR UPDATE SKIP LOCKED
            ), claimed AS (
                UPDATE public."AnalyticsOutboxMessages" m SET "ProcessingStatus" = 'processing',
                    "AttemptCount" = LEAST(m."AttemptCount" + 1, 2147483646), "LeaseOwner" = @owner,
                    "LeaseToken" = gen_random_uuid(), "LeaseExpiresAtUtc" = CURRENT_TIMESTAMP + @lease
                FROM candidates WHERE m."SequenceNo" = candidates."SequenceNo" RETURNING m.*
            )
            SELECT "SequenceNo", "EventId", "EventType", "SchemaVersion", "AggregateType", "AggregateId", "OccurredAtUtc",
                "CorrelationId", "CausationId", "SourceType", "SourceKey", "Payload"::text, "LeaseOwner", "LeaseToken", "AttemptCount"
            FROM claimed ORDER BY ("EventType" = ANY(@revocations)) DESC, "IsPriority" DESC, "SequenceNo"
            """);
        command.Parameters.AddWithValue("batch", batchSize);
        command.Parameters.AddWithValue("revocations", PriorityPurgeTypes);
        command.Parameters.AddWithValue("owner", owner);
        command.Parameters.AddWithValue("lease", TimeSpan.FromSeconds(options.LeaseSeconds));
        var claimed = new List<ClaimedEvent>(batchSize);
        await using (var rows = await command.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
                claimed.Add(new(rows.GetInt64(0), rows.GetGuid(1), rows.GetString(2), rows.GetInt32(3), rows.GetString(4),
                    rows.GetInt32(5), rows.GetDateTime(6), rows.GetGuid(7), rows.GetGuid(8), rows.GetString(9), rows.GetString(10),
                    rows.GetString(11), rows.GetGuid(12), rows.GetGuid(13), rows.GetInt32(14)));
        }
        return claimed;
    }

    public Task<bool> CompleteAsync(ClaimedEvent item, bool suppressed, CancellationToken ct) =>
        SettleAsync(item, suppressed ? "suppressed" : "delivered", null, TimeSpan.Zero, ct);

    internal async Task<HashSet<Guid>> RenewAsync(IReadOnlyList<ClaimedEvent> items, CancellationToken ct)
    {
        await using var command = connections.Source.CreateCommand("""
            UPDATE public."AnalyticsOutboxMessages" AS o
            SET "LeaseExpiresAtUtc" = clock_timestamp() + @lease
            FROM unnest(@ids, @tokens) AS batch(id, token)
            WHERE o."EventId" = batch.id AND o."LeaseToken" = batch.token AND o."LeaseOwner" = @owner
              AND o."ProcessingStatus" = 'processing' AND o."LeaseExpiresAtUtc" > clock_timestamp()
            RETURNING o."EventId"
            """);
        AddLeaseParameters(command, items);
        command.Parameters.AddWithValue("lease", TimeSpan.FromSeconds(options.LeaseSeconds));
        return await ReadIdsAsync(command, ct);
    }

    internal async Task<HashSet<Guid>> CompleteBatchAsync(IReadOnlyList<ClaimedEvent> items, bool[] suppressed, CancellationToken ct)
    {
        await using var command = connections.Source.CreateCommand("""
            UPDATE public."AnalyticsOutboxMessages" AS o
            SET "ProcessingStatus" = CASE WHEN batch.suppressed THEN 'suppressed' ELSE 'delivered' END,
                "LeaseOwner" = NULL, "LeaseToken" = NULL, "LeaseExpiresAtUtc" = NULL,
                "ProcessedAtUtc" = CURRENT_TIMESTAMP, "LastErrorCode" = NULL
            FROM unnest(@ids, @tokens, @suppressed) AS batch(id, token, suppressed)
            WHERE o."EventId" = batch.id AND o."LeaseToken" = batch.token AND o."LeaseOwner" = @owner
              AND o."ProcessingStatus" = 'processing'
            RETURNING o."EventId"
            """);
        AddLeaseParameters(command, items);
        command.Parameters.AddWithValue("suppressed", suppressed);
        return await ReadIdsAsync(command, ct);
    }

    internal async Task DeferAsync(IReadOnlyList<ClaimedEvent> items, string code, CancellationToken ct)
    {
        await using var command = connections.Source.CreateCommand("""
            UPDATE public."AnalyticsOutboxMessages" AS o
            SET "ProcessingStatus" = 'pending', "AttemptCount" = GREATEST(0, o."AttemptCount" - 1),
                "LeaseOwner" = NULL, "LeaseToken" = NULL, "LeaseExpiresAtUtc" = NULL,
                "NextAttemptAtUtc" = CURRENT_TIMESTAMP + @delay, "ProcessedAtUtc" = NULL, "LastErrorCode" = @code
            FROM unnest(@ids, @tokens) AS batch(id, token)
            WHERE o."EventId" = batch.id AND o."LeaseToken" = batch.token AND o."LeaseOwner" = @owner
              AND o."ProcessingStatus" = 'processing'
            """);
        AddLeaseParameters(command, items);
        command.Parameters.AddWithValue("delay", TimeSpan.FromSeconds(options.RecoveryIntervalSeconds));
        command.Parameters.AddWithValue("code", code);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void AddLeaseParameters(NpgsqlCommand command, IReadOnlyList<ClaimedEvent> items)
    {
        command.Parameters.AddWithValue("ids", items.Select(x => x.EventId).ToArray());
        command.Parameters.AddWithValue("tokens", items.Select(x => x.LeaseToken).ToArray());
        command.Parameters.AddWithValue("owner", items[0].LeaseOwner);
    }

    private static async Task<HashSet<Guid>> ReadIdsAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var ids = new HashSet<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        return ids;
    }

    public async Task<int> CleanupAsync(CancellationToken ct)
    {
        if (options.DeliveredRetentionDays == 0 && options.SuppressedRetentionDays == 0) return 0;
        await using var command = connections.Source.CreateCommand($"""
            WITH expired AS (
                SELECT o."SequenceNo" FROM public."AnalyticsOutboxMessages" AS o
                WHERE {AnalyticsOutboxMessage.RetentionCandidatePredicate}
                  AND EXISTS (SELECT 1 FROM public."AnalyticsOutboxIdentities" AS i WHERE i."EventId" = o."EventId")
                  AND "ProcessedAtUtc" < GREATEST(@delivered, @suppressed)
                  AND (("ProcessingStatus" = 'delivered' AND "ProcessedAtUtc" < @delivered)
                    OR ("ProcessingStatus" = 'suppressed' AND "ProcessedAtUtc" < @suppressed))
                ORDER BY "ProcessedAtUtc", "SequenceNo"
                LIMIT @batch FOR UPDATE OF o SKIP LOCKED
            )
            DELETE FROM public."AnalyticsOutboxMessages" AS o USING expired
            WHERE o."SequenceNo" = expired."SequenceNo"
            """);
        var now = DateTime.UtcNow;
        command.Parameters.AddWithValue("delivered", options.DeliveredRetentionDays == 0 ? DateTime.MinValue : now.AddDays(-options.DeliveredRetentionDays));
        command.Parameters.AddWithValue("suppressed", options.SuppressedRetentionDays == 0 ? DateTime.MinValue : now.AddDays(-options.SuppressedRetentionDays));
        command.Parameters.AddWithValue("batch", options.CleanupBatchSize);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> HoldForConsentAsync(ClaimedEvent item, int taskId, long observedTransitions,
        DateTime expiresAtUtc, CancellationToken ct)
    {
        await using var connection = await connections.Source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Use the lock taken by the source trigger. If it runs second, it will see and wake this hold.
        await using var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1413567554, @task_id)", connection, transaction);
        gate.Parameters.AddWithValue("task_id", taskId);
        await gate.ExecuteNonQueryAsync(ct);

        // Count visible transitions instead of comparing sequence maxima: lower sequences can commit late.
        await using var command = new NpgsqlCommand("""
            WITH decision AS (
                SELECT count(*) > @observed AS wake FROM public."AnalyticsOutboxMessages" o
                WHERE o."AggregateType" = 'task' AND o."AggregateId" = @task_id AND o."EventType" = ANY(@wake_types)
            )
            UPDATE public."AnalyticsOutboxMessages" SET
                "ProcessingStatus" = CASE WHEN decision.wake THEN 'pending' ELSE 'awaiting_consent' END,
                "AttemptCount" = 0,
                "LeaseOwner" = NULL, "LeaseToken" = NULL, "LeaseExpiresAtUtc" = NULL,
                "NextAttemptAtUtc" = CASE WHEN decision.wake THEN CURRENT_TIMESTAMP ELSE GREATEST(CURRENT_TIMESTAMP, @expires_at) END,
                "ProcessedAtUtc" = NULL,
                "LastErrorCode" = NULL
            FROM decision
            WHERE "EventId" = @id AND "ProcessingStatus" = 'processing' AND "LeaseOwner" = @owner AND "LeaseToken" = @token
            """, connection, transaction);
        command.Parameters.AddWithValue("observed", observedTransitions);
        command.Parameters.AddWithValue("task_id", taskId);
        command.Parameters.AddWithValue("wake_types", ConsentWakeTypes);
        command.Parameters.AddWithValue("expires_at", expiresAtUtc);
        command.Parameters.AddWithValue("id", item.EventId);
        command.Parameters.AddWithValue("owner", item.LeaseOwner);
        command.Parameters.AddWithValue("token", item.LeaseToken);
        var settled = await command.ExecuteNonQueryAsync(ct) == 1;
        await transaction.CommitAsync(ct);
        return settled;
    }

    public async Task<string?> FailAsync(ClaimedEvent item, string code, bool permanent, CancellationToken ct)
    {
        // Consent withdrawals and task/access purges remain reclaimable until delivered. Malformed events need operator review.
        var retry = !permanent && (item.IsPriorityPurge || item.AttemptCount < options.MaxAttempts);
        var state = retry ? "pending" : "failed";
        var delay = retry ? options.RetryDelay(item.AttemptCount, Random.Shared.NextDouble()) : TimeSpan.Zero;
        return await SettleAsync(item, state, code, delay, ct) ? state : null;
    }

    private async Task<bool> SettleAsync(ClaimedEvent item, string state, string? error, TimeSpan delay, CancellationToken ct)
    {
        await using var command = connections.Source.CreateCommand("""
            UPDATE public."AnalyticsOutboxMessages" SET "ProcessingStatus" = @state,
                "LeaseOwner" = NULL, "LeaseToken" = NULL, "LeaseExpiresAtUtc" = NULL,
                "NextAttemptAtUtc" = CASE WHEN @state = 'pending' THEN CURRENT_TIMESTAMP + @delay ELSE "NextAttemptAtUtc" END,
                "ProcessedAtUtc" = CASE WHEN @state = 'pending' THEN NULL ELSE CURRENT_TIMESTAMP END,
                "LastErrorCode" = @error
            WHERE "EventId" = @id AND "ProcessingStatus" = 'processing' AND "LeaseOwner" = @owner AND "LeaseToken" = @token
            """);
        command.Parameters.AddWithValue("state", state);
        command.Parameters.AddWithValue("delay", delay);
        command.Parameters.AddWithValue("error", NpgsqlTypes.NpgsqlDbType.Varchar, (object?)error ?? DBNull.Value);
        command.Parameters.AddWithValue("id", item.EventId);
        command.Parameters.AddWithValue("owner", item.LeaseOwner);
        command.Parameters.AddWithValue("token", item.LeaseToken);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<Backlog> ReadBacklogAsync(CancellationToken ct)
    {
        await using var command = connections.Source.CreateCommand("""
            SELECT count(*) FILTER (WHERE "ProcessingStatus" = 'pending'),
                   count(*) FILTER (WHERE "ProcessingStatus" = 'processing'),
                   count(*) FILTER (WHERE "ProcessingStatus" = 'failed'),
                   count(*) FILTER (WHERE "EventType" = ANY(@revocations) AND "ProcessingStatus" IN ('pending', 'processing')),
                   count(*) FILTER (WHERE "EventType" = ANY(@revocations) AND "ProcessingStatus" = 'failed'),
                   COALESCE(GREATEST(0, extract(epoch FROM CURRENT_TIMESTAMP - min("OccurredAtUtc")
                       FILTER (WHERE "ProcessingStatus" IN ('pending', 'processing')))), 0)::double precision,
                   count(*) FILTER (WHERE "ProcessingStatus" = 'awaiting_consent')
            FROM public."AnalyticsOutboxMessages"
            WHERE "ProcessingStatus" IN ('pending', 'processing', 'awaiting_consent', 'failed')
            """);
        command.Parameters.AddWithValue("revocations", PriorityPurgeTypes);
        await using var rows = await command.ExecuteReaderAsync(ct);
        await rows.ReadAsync(ct);
        return new(rows.GetInt64(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3), rows.GetInt64(4),
            rows.GetDouble(5), rows.GetInt64(6));
    }

    public async Task<bool> HasFailedWithdrawalAsync(CancellationToken ct)
    {
        await using var command = connections.Source.CreateCommand("""
            SELECT EXISTS (SELECT 1 FROM public."AnalyticsOutboxMessages"
                WHERE "ProcessingStatus" = 'failed' AND "EventType" = ANY(@revocations))
            """);
        command.Parameters.AddWithValue("revocations", PriorityPurgeTypes);
        return await command.ExecuteScalarAsync(ct) is true;
    }
}
