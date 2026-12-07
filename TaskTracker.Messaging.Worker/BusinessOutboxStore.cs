using Npgsql;
using NpgsqlTypes;
using TaskTracker.Core.Messaging;

namespace TaskTracker.Messaging.Worker;

public sealed record OutboxClaim(TaskInvitationEmailRequestedV1 Message, Guid LeaseToken, int PublishAttempt, int DeliveryAttempt);

public sealed class BusinessOutboxStore(NpgsqlDataSource source, MessagingWorkerOptions? options = null)
{
    private readonly int _dispatchAfterInvitationId = options?.DevelopmentDispatchAfterInvitationId ?? 0;
    private readonly int[] _quarantinedInvitationIds = options?.DevelopmentQuarantinedInvitationIds ?? [];

    public async Task<OutboxClaim?> ClaimAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            WITH candidate AS (
                SELECT "Id" FROM "BusinessOutboxMessages"
                WHERE "DeliveryStatus" = 'Pending' AND "PublishedAtUtc" IS NULL
                  AND "NextAttemptAtUtc" <= CURRENT_TIMESTAMP
                  AND "InvitationId" > @dispatchAfter
                  AND "InvitationId" <> ALL(@quarantined)
                  AND ("LockedUntilUtc" IS NULL OR "LockedUntilUtc" <= CURRENT_TIMESTAMP)
                ORDER BY "NextAttemptAtUtc", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE "BusinessOutboxMessages" o SET "LeaseToken" = @token,
                "LockedUntilUtc" = clock_timestamp() + interval '60 seconds',
                "AttemptCount" = LEAST(o."AttemptCount", 2147483646) + 1
            FROM candidate WHERE o."Id" = candidate."Id"
            RETURNING "EventId", "InvitationId", "TaskId", "InvitedUserId", "EventType",
                "SchemaVersion", "CreatedAtUtc", "AttemptCount", "DeliveryAttempt"
            """);
        var lease = Guid.NewGuid();
        command.Parameters.AddWithValue("token", lease);
        command.Parameters.AddWithValue("dispatchAfter", _dispatchAfterInvitationId);
        command.Parameters.AddWithValue("quarantined", _quarantinedInvitationIds);
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct)
            ? new(new(row.GetGuid(0), row.GetInt32(1), row.GetInt32(2), row.GetInt32(3), row.GetString(4),
                row.GetInt32(5), row.GetDateTime(6)), lease, row.GetInt32(7), row.GetInt32(8))
            : null;
    }

    public async Task<bool> SettleAsync(OutboxClaim claim, bool confirmed, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            UPDATE "BusinessOutboxMessages"
            SET "LeaseToken" = NULL, "LockedUntilUtc" = NULL,
                "PublishedAtUtc" = CASE WHEN @confirmed THEN clock_timestamp() ELSE NULL END,
                "NextAttemptAtUtc" = CASE WHEN @confirmed THEN "NextAttemptAtUtc" ELSE clock_timestamp() + @delay END,
                "LastErrorCode" = CASE WHEN "DeliveryStatus" = 'Dead' THEN "LastErrorCode" ELSE @error END
            WHERE "EventId" = @id AND "LeaseToken" = @token AND "PublishedAtUtc" IS NULL
            """);
        command.Parameters.AddWithValue("id", claim.Message.EventId);
        command.Parameters.AddWithValue("token", claim.LeaseToken);
        command.Parameters.AddWithValue("confirmed", confirmed);
        command.Parameters.AddWithValue("delay", RetryDelay(claim.PublishAttempt));
        command.Parameters.AddWithValue("error", NpgsqlDbType.Varchar, confirmed ? DBNull.Value : "broker_publish_unconfirmed");
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<(long Count, double OldestSeconds)> BacklogAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT count(*), COALESCE(EXTRACT(EPOCH FROM (clock_timestamp() - min("CreatedAtUtc"))), 0)::double precision
            FROM "BusinessOutboxMessages"
            WHERE "DeliveryStatus" = 'Pending' AND "PublishedAtUtc" IS NULL
              AND "InvitationId" > @dispatchAfter AND "InvitationId" <> ALL(@quarantined)
            """);
        command.Parameters.AddWithValue("dispatchAfter", _dispatchAfterInvitationId);
        command.Parameters.AddWithValue("quarantined", _quarantinedInvitationIds);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return (reader.GetInt64(0), Math.Max(0, reader.GetDouble(1)));
    }

    internal static TimeSpan RetryDelay(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(300, 2 << Math.Clamp(attempt - 1, 0, 8)));
}
