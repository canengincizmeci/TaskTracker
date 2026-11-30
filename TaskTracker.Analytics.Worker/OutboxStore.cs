using Microsoft.Extensions.Options;
using Npgsql;

namespace TaskTracker.Analytics.Worker;

public sealed record ClaimedEvent(long SequenceNo, Guid EventId, string EventType, int SchemaVersion,
    string AggregateType, int AggregateId, DateTime OccurredAtUtc, Guid CorrelationId, Guid CausationId,
    string SourceType, string SourceKey, string Payload, Guid LeaseOwner, Guid LeaseToken, int AttemptCount)
{
    public const string OwnerGranted = "task.ml_consent.granted";
    public const string OwnerRevoked = "task.ml_consent.revoked";
    public const string CollaborativeGranted = "task.collaborative_ml_consent.granted";
    public const string CollaborativeRevoked = "task.collaborative_ml_consent.revoked";
    public const string ScopeInvalidated = "task.consent_scope.invalidated";
    public const string TaskDeleted = "task.activity.TaskDeleted";
    public const string ParticipantRemoved = "task.activity.ParticipantRemoved";
    public const string InvitationAccepted = "task.activity.InvitationAccepted";
    public const string InvitationRejected = "task.activity.InvitationRejected";
    public const string InvitationCancelled = "task.activity.InvitationCancelled";

    public bool IsRevocation => EventType is OwnerRevoked or CollaborativeRevoked or ScopeInvalidated or TaskDeleted;
    public bool IsPriorityPurge => IsRevocation || EventType == ParticipantRemoved;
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
        ClaimedEvent.ScopeInvalidated,
        ClaimedEvent.TaskDeleted,
        ClaimedEvent.ParticipantRemoved,
        ClaimedEvent.InvitationAccepted,
        ClaimedEvent.InvitationRejected,
        ClaimedEvent.InvitationCancelled
    ];

    public async Task<IReadOnlyList<ClaimedEvent>> ClaimAsync(Guid owner, int batchSize, CancellationToken ct)
    {
        await using var connection = await connections.Source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // A lost lease has an unknown delivery outcome, even on the last attempt. Reclaim it to check the receipt.
        // Rows in awaiting_consent become claimable immediately when woken to pending, or at their retention deadline.
        await using var command = new NpgsqlCommand("""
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
            """, connection, transaction);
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
        await transaction.CommitAsync(ct);
        return claimed;
    }

    public Task<bool> CompleteAsync(ClaimedEvent item, bool suppressed, CancellationToken ct) =>
        SettleAsync(item, suppressed ? "suppressed" : "delivered", null, TimeSpan.Zero, ct);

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
