using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskTracker.Analytics.Worker;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Tests;

public class PostgreSqlAnalyticsWorkerTests
{
    [PostgreSqlFact]
    public async Task Concurrent_claims_skip_locked_rows_and_never_share_a_lease()
    {
        await using var fixture = await Fixture.CreateAsync(previousMigration: "20261130132417_AddAnalyticsOutboxPersistence");
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 12);
        await db.Database.MigrateAsync();
        Assert.Equal(12, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "pending" && x.AttemptCount == 0));
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            SELECT 1 FROM "AnalyticsOutboxMessages" ORDER BY "SequenceNo" LIMIT 1 FOR UPDATE
            """);

        var batches = await Task.WhenAll(fixture.Outbox.ClaimAsync(Guid.NewGuid(), 7, default),
            fixture.Outbox.ClaimAsync(Guid.NewGuid(), 7, default)).WaitAsync(TimeSpan.FromSeconds(15));
        var claimed = batches.SelectMany(x => x).ToList();
        Assert.Equal(11, claimed.Count);
        Assert.Equal(11, claimed.Select(x => x.EventId).Distinct().Count());
        Assert.All(claimed, row => Assert.Equal(1, row.AttemptCount));
        await transaction.RollbackAsync();
        var remaining = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default));
        Assert.DoesNotContain(remaining.EventId, claimed.Select(x => x.EventId));
        Assert.True(remaining.SequenceNo < claimed.Min(x => x.SequenceNo));
    }

    [PostgreSqlFact]
    public async Task A_withdrawal_orders_after_an_in_flight_delivery_and_removes_the_just_committed_payload()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 1);
        var item = SafeEvent.Parse(Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default)));
        var checkedSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var delivery = fixture.Analytics.DeliverAsync(item, async ct =>
        {
            var authorized = await fixture.Consent.CanDeliverAsync(item, ct);
            checkedSource.TrySetResult(authorized);
            await release.Task.WaitAsync(ct);
            return authorized;
        }, deadline.Token);

        Task<DeliveryOutcome> purge;
        try
        {
            Assert.True(await checkedSource.Task.WaitAsync(deadline.Token));
            Assert.True((await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(1,
                new() { Granted = false, Version = 0 }, 1)).Success);
            Assert.False(await fixture.Consent.CanDeliverAsync(item, deadline.Token));
            var revoked = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, deadline.Token));
            Assert.True(revoked.IsRevocation);
            purge = fixture.Delivery.ProcessAsync(revoked, deadline.Token);
        }
        finally { release.TrySetResult(); }

        Assert.Equal(DeliveryOutcome.Delivered, await delivery);
        Assert.Equal(DeliveryOutcome.Revoked, await purge);
        Assert.Equal(0L, await fixture.CountAsync("events"));
        Assert.Equal(2L, await fixture.CountAsync("event_receipts"));
    }

    [PostgreSqlFact]
    public async Task Source_acknowledgement_error_after_target_commit_recovers_even_at_the_retry_limit()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions { MaxAttempts = 1 });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 1);
        var first = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "AnalyticsOutboxMessages" ADD CONSTRAINT "TestBlockAcknowledgement"
            CHECK ("ProcessingStatus" <> 'delivered') NOT VALID
            """);
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        await worker.ProcessOneAsync(first, default);
        Assert.Equal(1L, await fixture.CountAsync("events"));
        Assert.Equal("processing", (await db.AnalyticsOutboxMessages.AsNoTracking().SingleAsync()).ProcessingStatus);

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"AnalyticsOutboxMessages\" DROP CONSTRAINT \"TestBlockAcknowledgement\"");
        await ExpireLeaseAsync(db, first.EventId);
        var replay = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        Assert.Equal(first.EventId, replay.EventId);
        Assert.NotEqual(first.LeaseToken, replay.LeaseToken);
        Assert.Equal(2, replay.AttemptCount);
        Assert.False(await fixture.Outbox.CompleteAsync(first, false, default));
        Assert.Equal(DeliveryOutcome.Duplicate, await fixture.Delivery.ProcessAsync(replay, default));
        Assert.True(await fixture.Outbox.CompleteAsync(replay, false, default));
        Assert.Equal(1L, await fixture.CountAsync("events"));
        Assert.Equal(1L, await fixture.CountAsync("event_receipts"));
    }

    [PostgreSqlFact]
    public async Task Destination_outage_preserves_data_and_withdrawal_attempt_budgets()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions { MaxAttempts = 2, BaseRetrySeconds = 30, MaxRetrySeconds = 90 });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 1);
        var options = fixture.Options;
        var unavailable = new NpgsqlConnectionStringBuilder(fixture.Target.ConnectionString) { Database = $"absent_{Guid.NewGuid():N}" };
        await using var connections = new WorkerConnections(fixture.Source.ConnectionString, unavailable.ConnectionString);
        var offline = new AnalyticsStore(connections);
        using var telemetry = new WorkerTelemetry();
        using var worker = new AnalyticsWorker(fixture.Outbox, new EventDelivery(new SourceConsent(connections), offline),
            telemetry, options, NullLogger<AnalyticsWorker>.Instance);
        Assert.Equal(HealthStatus.Unhealthy, (await new WorkerHealthCheck(fixture.Outbox, offline)
            .CheckHealthAsync(new HealthCheckContext())).Status);

        var item = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        await worker.ProcessOneAsync(item, default);
        var failedAttempt = await db.AnalyticsOutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal("pending", failedAttempt.ProcessingStatus);
        Assert.Equal(0, failedAttempt.AttemptCount);
        Assert.True(failedAttempt.NextAttemptAtUtc > DateTime.UtcNow);
        Assert.Empty(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        await MakeRetryDueAsync(db, item.EventId);
        await worker.ProcessOneAsync(Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default)), default);
        Assert.Equal(0, (await db.AnalyticsOutboxMessages.AsNoTracking().SingleAsync()).AttemptCount);

        var task = await db.TaskRequests.SingleAsync();
        var revoke = await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(1,
            new() { Granted = false, Version = task.Version }, 1);
        Assert.True(revoke.Success, revoke.Message);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var withdrawal = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
            Assert.True(withdrawal.IsRevocation);
            Assert.Equal(1, withdrawal.AttemptCount);
            await worker.ProcessOneAsync(withdrawal, default);
            await MakeRetryDueAsync(db, withdrawal.EventId);
        }
        var recovered = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        using var live = fixture.Worker(telemetry);
        await live.ProcessOneAsync(recovered, default);
        Assert.Equal(0L, (await fixture.Outbox.ReadBacklogAsync(default)).Failed);
        Assert.Equal(1L, await fixture.CountAsync("event_receipts"));
        await MakeRetryDueAsync(db, item.EventId);
        await live.ProcessOneAsync(Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default)), default);
        Assert.Equal("suppressed", await db.AnalyticsOutboxMessages.Where(x => x.EventId == item.EventId)
            .Select(x => x.ProcessingStatus).SingleAsync());
        Assert.Equal(TimeSpan.FromSeconds(30), options.Value.RetryDelay(1, 0));
        Assert.Equal(TimeSpan.FromSeconds(60), options.Value.RetryDelay(2, 0));
        Assert.Equal(TimeSpan.FromSeconds(90), options.Value.RetryDelay(20, 1));
    }

    [PostgreSqlFact]
    public async Task Hosted_worker_pauses_claims_during_target_shutdown_and_resumes_without_spending_attempts()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions
        {
            BatchSize = 32, Concurrency = 4, MaxAttempts = 1, PollMilliseconds = 50, RecoveryIntervalSeconds = 1
        });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        await worker.StartAsync(default);
        try
        {
            await WaitUntilAsync(() => Task.FromResult(ReadMetric(telemetry, "TargetCircuitState").GetString() == "Closed"));
            await fixture.ExecuteTargetAsync("""
                CREATE FUNCTION analytics.test_outage() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE SQLSTATE '57P01'; END $$;
                CREATE TRIGGER test_outage BEFORE INSERT ON analytics.events
                FOR EACH STATEMENT EXECUTE FUNCTION analytics.test_outage();
                """);
            await SeedMessagesAsync(db, 48);
            await WaitUntilAsync(async () => ReadMetric(telemetry, "TargetCircuitState").GetString() == "Open" &&
                await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "pending" && x.AttemptCount == 0) == 48);
            Assert.Equal(1, ReadMetric(telemetry, "Claims").GetInt64());
            Assert.Equal(32, ReadMetric(telemetry, "LastClaimSize").GetInt32());
            Assert.Equal(0, await fixture.CountAsync("events"));
            await fixture.ExecuteTargetAsync("DROP TRIGGER test_outage ON analytics.events");
            await WaitUntilAsync(async () => await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "delivered") == 48);
            Assert.Equal("Closed", ReadMetric(telemetry, "TargetCircuitState").GetString());
            Assert.Equal(48, await fixture.CountAsync("event_receipts"));
            Assert.Equal(0, await db.AnalyticsOutboxMessages.CountAsync(x => x.AttemptCount != 1));
        }
        finally { await worker.StopAsync(default); }
    }

    [PostgreSqlFact]
    public async Task Hosted_batch_renews_queued_leases_and_stops_claiming_before_draining()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions
        {
            BatchSize = 20, Concurrency = 2, LeaseSeconds = 3, ProcessingTimeoutSeconds = 2,
            ShutdownGraceSeconds = 3, PollMilliseconds = 50
        });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 20);
        for (var i = 1; i <= 20; i++) await SeedMessagesAsync(db, 1, taskId: i);
        await fixture.ExecuteTargetAsync("""
            CREATE FUNCTION analytics.test_slow() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_sleep(.6); RETURN NULL; END $$;
            CREATE TRIGGER test_slow BEFORE INSERT ON analytics.events
            FOR EACH STATEMENT EXECUTE FUNCTION analytics.test_slow();
            """);
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        await worker.StartAsync(default);
        try
        {
            await WaitUntilAsync(async () => await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "processing") >= 18);
            var start = DateTime.UtcNow;
            var peak = 0;
            while (DateTime.UtcNow - start < TimeSpan.FromSeconds(3.3))
            {
                peak = Math.Max(peak, await fixture.CountTargetTaskLocksAsync());
                await Task.Delay(100);
            }
            Assert.Equal(2, peak);
            Assert.Empty(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 20, default));
            var beforeStop = await fixture.CountAsync("events");
            await worker.StopAsync(default);
            var afterStop = await fixture.CountAsync("events");
            Assert.InRange(afterStop - beforeStop, 0, 2);
            Assert.Equal(afterStop, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "delivered"));
            Assert.Equal(0, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "processing"));
            Assert.Equal(1, ReadMetric(telemetry, "Claims").GetInt64());

            using var restarted = fixture.Worker(telemetry);
            await restarted.StartAsync(default);
            try { await WaitUntilAsync(async () => await fixture.CountAsync("events") == 20); }
            finally { await restarted.StopAsync(default); }
            Assert.Equal(20, await fixture.CountAsync("event_receipts"));
        }
        finally { await worker.StopAsync(default); }
    }

    [PostgreSqlFact]
    public async Task Forced_shutdown_leaves_uncommitted_batch_leases_for_restart()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions
        {
            BatchSize = 8, Concurrency = 1, LeaseSeconds = 3, ProcessingTimeoutSeconds = 2,
            ShutdownGraceSeconds = 1, PollMilliseconds = 50
        });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 8);
        await using var connection = new NpgsqlConnection(fixture.Target.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1413567553, 1)", connection, transaction);
        await command.ExecuteNonQueryAsync();

        using var telemetry = new WorkerTelemetry();
        using var stopping = fixture.Worker(telemetry);
        await stopping.StartAsync(default);
        await WaitUntilAsync(async () => await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "processing") == 8);
        await stopping.StopAsync(default);
        Assert.Equal(0, await fixture.CountAsync("events"));
        Assert.Equal(8, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "processing"));
        await transaction.CommitAsync();

        using var restarting = fixture.Worker(telemetry);
        await restarting.StartAsync(default);
        try
        {
            await WaitUntilAsync(async () => await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "delivered") == 8);
            Assert.Equal(8, await fixture.CountAsync("event_receipts"));
        }
        finally { await restarting.StopAsync(default); }
    }

    [PostgreSqlFact]
    public async Task Revocation_waits_for_an_authorized_target_batch_and_purges_it_across_workers()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions { BatchSize = 8, Concurrency = 2, PollMilliseconds = 50 });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 8);
        await fixture.ExecuteTargetAsync("""
            CREATE FUNCTION analytics.test_batch_gate() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_advisory_xact_lock(1413567559, 1); RETURN NULL; END $$;
            CREATE TRIGGER test_batch_gate BEFORE INSERT ON analytics.events
            FOR EACH STATEMENT EXECUTE FUNCTION analytics.test_batch_gate();
            """);
        await using var connection = new NpgsqlConnection(fixture.Target.ConnectionString);
        await connection.OpenAsync();
        await using var gate = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1413567559, 1)", connection, gate);
        await command.ExecuteNonQueryAsync();
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        await worker.StartAsync(default);
        await WaitUntilAsync(async () => await fixture.CountTargetTaskLocksAsync() == 1);
        // The target statement reached its trigger after the source snapshot was authorized.
        await WaitUntilAsync(async () => await fixture.HasBlockedTargetWriterAsync());
        var task = await db.TaskRequests.SingleAsync();
        Assert.True((await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(1,
            new() { Granted = false, Version = task.Version }, 1)).Success);
        using var second = fixture.Worker(telemetry);
        await second.StartAsync(default);
        try
        {
            await WaitUntilAsync(() => db.AnalyticsOutboxMessages.AnyAsync(x =>
                x.EventType == ClaimedEvent.OwnerRevoked && x.ProcessingStatus == "processing"));
            await gate.CommitAsync();
            await WaitUntilAsync(() => db.AnalyticsOutboxMessages.AnyAsync(x =>
                x.EventType == ClaimedEvent.OwnerRevoked && x.ProcessingStatus == "delivered"));
            Assert.Equal(0, await fixture.CountAsync("events"));
            Assert.Equal(0, await fixture.CountAsync("event_objects"));
            Assert.Equal(9, await fixture.CountAsync("event_receipts"));
        }
        finally
        {
            await worker.StopAsync(default);
            await second.StopAsync(default);
        }
    }

    [PostgreSqlFact]
    public async Task Readiness_distinguishes_source_outage_from_target_outage()
    {
        await using var fixture = await Fixture.CreateAsync();
        var absent = new NpgsqlConnectionStringBuilder(fixture.Source.ConnectionString)
            { Database = $"absent_{Guid.NewGuid():N}" }.ConnectionString;
        await using var badSource = new WorkerConnections(absent, fixture.Target.ConnectionString);
        await using var badTarget = new WorkerConnections(fixture.Source.ConnectionString, absent);
        var context = new HealthCheckContext();
        var checksSource = new WorkerHealthCheck(new OutboxStore(badSource, fixture.Options), fixture.Analytics);
        var sourceResult = await checksSource.CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Unhealthy, sourceResult.Status);
        Assert.Equal(false, sourceResult.Data["sourceReady"]);
        Assert.Equal(true, sourceResult.Data["targetReady"]);
        var checksTarget = new WorkerHealthCheck(fixture.Outbox, new AnalyticsStore(badTarget));
        var targetResult = await checksTarget.CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Unhealthy, targetResult.Status);
        Assert.Equal(true, targetResult.Data["sourceReady"]);
        Assert.Equal(false, targetResult.Data["targetReady"]);

        await fixture.ExecuteTargetAsync("ALTER TABLE analytics.events RENAME COLUMN payload TO missing_payload");
        var malformedSchema = await new WorkerHealthCheck(fixture.Outbox, fixture.Analytics).CheckHealthAsync(context);
        Assert.Equal(HealthStatus.Unhealthy, malformedSchema.Status);
        Assert.Equal(false, malformedSchema.Data["targetReady"]);
    }

    [PostgreSqlFact]
    public async Task Activity_trigger_keeps_large_statements_in_the_calling_schema()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE SCHEMA "isolated-outbox";
            CREATE TABLE "isolated-outbox"."TaskActivities" (LIKE public."TaskActivities" INCLUDING ALL);
            CREATE TABLE "isolated-outbox"."AnalyticsOutboxMessages" (LIKE public."AnalyticsOutboxMessages" INCLUDING ALL);
            CREATE TRIGGER isolated_analytics_capture AFTER INSERT ON "isolated-outbox"."TaskActivities"
                REFERENCING NEW TABLE AS inserted_task_activities
                FOR EACH STATEMENT EXECUTE FUNCTION public.record_analytics_task_activity_events();

            INSERT INTO "isolated-outbox"."TaskActivities" ("TaskRequestId", "ActorUserId", "ActivityType")
            SELECT 1, 1, 'TaskDetailsUpdated' FROM generate_series(1, 50001);
            """);
        var count = await db.Database.SqlQueryRaw<long>("""
            SELECT count(DISTINCT "SourceKey") AS "Value" FROM "isolated-outbox"."AnalyticsOutboxMessages"
            """).SingleAsync();
        Assert.Equal(50001, count);
        Assert.Empty(await db.AnalyticsOutboxMessages.ToListAsync());
    }

    [PostgreSqlFact]
    public async Task Retention_keeps_critical_history_and_replay_identity_after_purge()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions
        {
            CleanupBatchSize = 1, DeliveredRetentionDays = 1, SuppressedRetentionDays = 1
        });
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 6);
        var batch = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 6, default);
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        await worker.ProcessOneAsync(batch[0], default);
        await fixture.Outbox.CompleteAsync(batch[1], true, default);
        await fixture.Outbox.HoldForConsentAsync(batch[2], 1, 0, DateTime.UtcNow.AddDays(1), default);
        await fixture.Outbox.FailAsync(batch[3], "test", true, default);
        await fixture.Outbox.FailAsync(batch[4], "test", false, default);

        var task = await db.TaskRequests.SingleAsync();
        Assert.True((await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(1,
            new() { Granted = false, Version = task.Version }, 1)).Success);
        var purge = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        Assert.True(purge.IsRevocation);
        await worker.ProcessOneAsync(purge, default);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "AnalyticsOutboxMessages" SET "ProcessedAtUtc" = CURRENT_TIMESTAMP - interval '2 days'
            """);
        await using (var blocker = fixture.Source.CreateContext())
        await using (var rowLock = await blocker.Database.BeginTransactionAsync())
        {
            await blocker.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT 1 FROM "AnalyticsOutboxMessages" WHERE "EventId" = {batch[0].EventId} FOR UPDATE
                """);
            Assert.Equal(1, await fixture.Outbox.CleanupAsync(default));
            Assert.True(await db.AnalyticsOutboxMessages.AnyAsync(x => x.EventId == batch[0].EventId));
            await SeedMessagesAsync(db, 1);
            await rowLock.CommitAsync();
        }
        Assert.Equal(1, await fixture.Outbox.CleanupAsync(default));
        Assert.Equal(0, await fixture.Outbox.CleanupAsync(default));
        Assert.False(await db.AnalyticsOutboxMessages.AnyAsync(x => x.EventId == batch[0].EventId || x.EventId == batch[1].EventId));
        Assert.Equal(6, await db.AnalyticsOutboxMessages.CountAsync());
        Assert.True(await db.AnalyticsOutboxMessages.AnyAsync(x => x.EventId == purge.EventId));

        // Simulate re-emission under the same domain key after the payload has been removed.
        var replay = batch[0];
        Assert.Equal(0, await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "AnalyticsOutboxMessages" ("EventId", "EventType", "SchemaVersion", "AggregateType", "AggregateId",
                "OccurredAtUtc", "CorrelationId", "CausationId", "SourceType", "SourceKey", "Payload")
            VALUES (gen_random_uuid(), {replay.EventType}, 1, 'task', 1, CURRENT_TIMESTAMP,
                gen_random_uuid(), gen_random_uuid(), {replay.SourceType}, {replay.SourceKey}, jsonb_build_object())
            """));
        Assert.Equal(0, await fixture.CountAsync("events"));
        Assert.Equal(2, await fixture.CountAsync("event_receipts"));
        var downgrade = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.MigrateAsync("20261130151836_AddAnalyticsConsentLifecycleAndPurge"));
        Assert.Contains("replay protection", downgrade.MessageText);
    }

    private static JsonElement ReadMetric(WorkerTelemetry telemetry, string property) =>
        JsonSerializer.SerializeToElement(telemetry.Snapshot()).GetProperty(property);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!await condition()) await Task.Delay(50, timeout.Token);
    }

    [PostgreSqlFact]
    public async Task Lower_sequences_that_commit_late_remain_claimable_and_deliverable()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var first = fixture.Source.CreateContext();
        await using var second = fixture.Source.CreateContext();
        await SeedTasksAsync(first, 1);
        await using var earlier = await first.Database.BeginTransactionAsync();
        await SeedMessagesAsync(first, 1);
        await SeedMessagesAsync(second, 1);
        var visible = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default));
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(visible, default));
        Assert.True(await fixture.Outbox.CompleteAsync(visible, false, default));
        await earlier.CommitAsync();
        var late = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default));
        Assert.True(late.SequenceNo < visible.SequenceNo);
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(late, default));
        Assert.Equal(2L, await fixture.CountAsync("events"));
    }

    [PostgreSqlFact]
    public async Task Every_participant_needs_current_consent_and_withdrawals_purge_only_their_task()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 2);
        db.TaskShares.AddRange(new TaskShare { TaskRequestId = 1, SharedWithUserId = 2, Permission = TaskPermission.Edit },
            new TaskShare { TaskRequestId = 1, SharedWithUserId = 3, Permission = TaskPermission.Edit });
        await db.SaveChangesAsync();
        await SetCollaborationAsync(db, 1, true);
        await SetCollaborationAsync(db, 3, true);

        // The assignment actor and target are different people. Until actor 2 grants, hold in awaiting_consent with 0 Analytics rows.
        await AddAssignmentAuditAsync(db);
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        foreach (var row in await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 20, default))
            await worker.ProcessOneAsync(row, default);
        Assert.Equal(0L, await fixture.CountAsync("events"));
        Assert.Equal(3, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "awaiting_consent"));

        // Once actor 2 grants, the held events wake automatically and deliver alongside independent task 2.
        await SetCollaborationAsync(db, 2, true);
        await SeedMessagesAsync(db, 1, taskId: 2);
        var ready = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 20, default);
        var collaborative = Assert.Single(ready, x => x.EventType == "task.activity.UserAssigned");
        var independent = Assert.Single(ready, x => x.EventType == "task.discussion.message_created");
        foreach (var row in ready)
        {
            var outcome = await fixture.Delivery.ProcessAsync(row, default);
            Assert.Equal(DeliveryOutcome.Delivered, outcome);
            Assert.True(await fixture.Outbox.CompleteAsync(row, false, default));
        }
        Assert.Equal(5L, await fixture.CountAsync("event_objects"));
        Assert.DoesNotContain("userId", await fixture.PayloadAsync(collaborative.EventId), StringComparison.OrdinalIgnoreCase);

        await SeedMessagesAsync(db, 1, actorUserId: 2);
        var pending = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        await SeedMessagesAsync(db, 1);
        await SetCollaborationAsync(db, 2, false);
        var priority = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        Assert.Equal(ClaimedEvent.CollaborativeRevoked, priority.EventType);
        Assert.Equal(DeliveryOutcome.Revoked, await fixture.Delivery.ProcessAsync(priority, default));
        Assert.True(await fixture.Outbox.CompleteAsync(priority, false, default));
        Assert.Equal(1L, await fixture.CountAsync("events"));
        Assert.Equal(1L, await fixture.CountAsync("event_objects"));
        Assert.Equal(DeliveryOutcome.Suppressed, await fixture.Delivery.ProcessAsync(pending, default));
        Assert.Equal(DeliveryOutcome.Duplicate, await fixture.Delivery.ProcessAsync(priority, default));

        await SetCollaborationAsync(db, 2, true);
        Assert.Equal(DeliveryOutcome.Duplicate, await fixture.Delivery.ProcessAsync(collaborative, default));
        Assert.Equal(1L, await fixture.CountAsync("events"));
    }

    [PostgreSqlFact]
    public async Task Canonical_phase_3a_event_shapes_deliver_with_task_provenance_and_workspace_events_are_suppressed()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var created = await TaskCollaborationTestServices.TaskRequests(db).AddTaskRequestAsync(new()
        {
            Title = "Private task", Description = "Private task body", Category = "Tests", MlConsentGranted = true
        }, 1);
        Assert.True(created.Success, created.Message);
        var task = await db.TaskRequests.SingleAsync();
        var service = TaskCollaborationTestServices.SubTasks(db);
        var child = SubTaskWorkflowTests.Data(await service.CreateAsync(task.Id, SubTaskWorkflowTests.Details(), 1));
        Assert.True((await service.UpdateAsync(task.Id, child.Id, new()
        {
            Version = child.Version, Title = child.Title, Description = child.Description, Priority = TaskPriority.High
        }, 1)).Success);
        db.TaskAttachments.Add(new()
        {
            TaskRequestId = task.Id, UploaderUserId = 1, Kind = TaskAttachmentKind.Task, OriginalFileName = "private.txt",
            StorageKey = "private-storage-key", ContentType = "text/plain", SizeBytes = 2
        });
        await db.SaveChangesAsync();
        Assert.True((await TaskCollaborationTestServices.Workspaces(db, 1).CreateAsync(new() { Name = "Private workspace" })).Success);

        var items = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 30, default);
        Assert.Equal(10, items.Count);
        foreach (var item in items)
        {
            var outcome = await fixture.Delivery.ProcessAsync(item, default);
            Assert.Equal(item.AggregateType == "workspace" ? DeliveryOutcome.Suppressed : DeliveryOutcome.Delivered, outcome);
            Assert.True(await fixture.Outbox.CompleteAsync(item, outcome == DeliveryOutcome.Suppressed, default));
        }
        Assert.Equal(9L, await fixture.CountAsync("events"));
        Assert.Equal(13L, await fixture.CountAsync("event_objects"));
        var attachment = Assert.Single(items, x => x.EventType == "task.attachment.added");
        Assert.DoesNotContain("private", await fixture.PayloadAsync(attachment.EventId), StringComparison.OrdinalIgnoreCase);
    }

    [PostgreSqlFact]
    public async Task Snapshot_features_survive_the_source_migration_round_trip_and_reach_analytics()
    {
        const string phase3A = "20261130132417_AddAnalyticsOutboxPersistence";
        const string processing = "20261130140346_AddAnalyticsOutboxProcessing";
        const string consent = "20261130151836_AddAnalyticsConsentLifecycleAndPurge";
        await using var fixture = await Fixture.CreateAsync(previousMigration: phase3A);
        await using var db = fixture.Source.CreateContext();
        var result = await TaskCollaborationTestServices.TaskRequests(db).AddTaskRequestAsync(new()
        {
            Title = "Snapshot migration test", Description = "Private test body", Category = "Tests",
            MlConsentGranted = true, UtcOffsetMinutes = -330, Priority = TaskPriority.High,
            DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5))
        }, 1);
        Assert.True(result.Success, result.Message);

        var snapshot = await db.TaskPlanningSnapshots.SingleAsync();
        var rows = db.AnalyticsOutboxMessages.AsNoTracking().Where(x => x.EventType == "task.plan.snapshot");
        var eventId = await rows.Select(x => x.EventId).SingleAsync();
        Assert.DoesNotContain("originalDueAtUtc", await rows.Select(x => x.Payload).SingleAsync());

        await db.Database.MigrateAsync(processing);
        Assert.Equal("pending", await rows.Select(x => x.ProcessingStatus).SingleAsync());
        await db.Database.MigrateAsync(consent);
        Assert.Contains("originalDueAtUtc", await rows.Select(x => x.Payload).SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "AnalyticsOutboxMessages" SET "ProcessingStatus" = 'awaiting_consent' WHERE "EventId" = {eventId}
            """);
        await db.Database.MigrateAsync(processing);
        Assert.Equal("pending", await rows.Select(x => x.ProcessingStatus).SingleAsync());
        Assert.DoesNotContain("originalDueAtUtc", await rows.Select(x => x.Payload).SingleAsync());
        await db.Database.MigrateAsync(phase3A);
        Assert.Equal(eventId, await rows.Select(x => x.EventId).SingleAsync());
        await db.Database.MigrateAsync();

        await fixture.DrainAsync();
        var payload = await fixture.PayloadAsync(eventId);
        using var document = JsonDocument.Parse(payload);
        var fields = document.RootElement;
        Assert.Equal(snapshot.OriginalDueAtUtc, fields.GetProperty("originalDueAtUtc").GetDateTime());
        Assert.Equal(-330, fields.GetProperty("initialUtcOffsetMinutes").GetInt32());
        Assert.Equal(snapshot.InitialPlannedCalendarDays, fields.GetProperty("initialPlannedCalendarDays").GetInt32());
        Assert.Equal(snapshot.InitialPlannedDurationSeconds, fields.GetProperty("initialPlannedDurationSeconds").GetInt64());
        Assert.Equal(snapshot.InitialVisibility.ToString(), fields.GetProperty("initialVisibility").GetString());
        Assert.Equal(snapshot.InitialTitleLength, fields.GetProperty("initialTitleLength").GetInt32());
        Assert.Equal(snapshot.InitialDescriptionLength, fields.GetProperty("initialDescriptionLength").GetInt32());
        Assert.DoesNotContain("Private test body", payload);
    }

    [PostgreSqlFact]
    public async Task Failed_target_transaction_rolls_back_payload_receipt_and_relationships_together()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 1);
        var item = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        await fixture.ExecuteTargetAsync("ALTER TABLE analytics.event_objects ADD CONSTRAINT test_reject CHECK (FALSE) NOT VALID");
        await Assert.ThrowsAsync<PostgresException>(() => fixture.Delivery.ProcessAsync(item, default));
        Assert.Equal(0L, await fixture.CountAsync("events"));
        Assert.Equal(0L, await fixture.CountAsync("event_receipts"));
        Assert.Equal(0L, await fixture.CountAsync("event_objects"));
        await fixture.ExecuteTargetAsync("ALTER TABLE analytics.event_objects DROP CONSTRAINT test_reject");

        // Simulate a payload from a compromised producer. Only the explicit scalar fields survive.
        item = item with { Payload = """{"taskId":1,"messageId":1,"attachmentCount":0,"email":"private@example.test","token":"sensitive","body":"raw message"}""" };
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(item, default));
        using var payload = JsonDocument.Parse(await fixture.PayloadAsync(item.EventId));
        Assert.Equal(["attachmentCount", "messageId", "taskId"], payload.RootElement.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(1L, await fixture.CountAsync("event_objects"));
    }

    [PostgreSqlFact]
    public async Task Large_batches_respect_the_claim_limit_and_preserve_queue_metrics()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await SeedTasksAsync(db, 1);
        await SeedMessagesAsync(db, 800);
        var batch = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 600, default).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(600, batch.Count);
        Assert.Equal(600, batch.Select(x => x.LeaseToken).Distinct().Count());
        var backlog = await fixture.Outbox.ReadBacklogAsync(default);
        Assert.Equal(200, backlog.Pending);
        Assert.Equal(600, backlog.Processing);
        Assert.Equal(0, backlog.Failed);
    }

    [PostgreSqlFact]
    public async Task Invitations_rejected_or_cancelled_never_delete_consented_task_events_or_leak_invitee_events()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        Assert.True((await tasks.AddTaskRequestAsync(new()
        {
            Title = "Solo task with invitations", Description = "Owner consented", Category = "Tests", MlConsentGranted = true
        }, 1)).Success);
        var task = await db.TaskRequests.AsNoTracking().SingleAsync();
        await fixture.DrainAsync();
        Assert.Equal(4L, await fixture.CountAsync("events"));

        // 1. Owner invites user 2 -> existing task events remain intact, owner can still deliver new events while pending.
        var ownerShares = TaskCollaborationTestServices.TaskShares(db, 1);
        Assert.True((await ownerShares.InviteUserToTask(new()
        {
            TaskRequestId = task.Id, Username = "pg-user2", Permission = TaskPermission.Edit, Message = "Join if available"
        })).Success);
        await fixture.DrainAsync();
        Assert.Equal(4L, await fixture.CountAsync("events"));
        Assert.Equal(1, await db.AnalyticsOutboxMessages.CountAsync(x =>
            x.EventType == "task.activity.UserInvited" && x.ProcessingStatus == "awaiting_consent"));

        task = await db.TaskRequests.AsNoTracking().SingleAsync();
        Assert.True((await tasks.StartTaskAsync(task.Id, new() { Version = task.Version }, 1)).Success);
        await fixture.DrainAsync();
        Assert.Equal(5L, await fixture.CountAsync("events"));

        // 2. User 2 rejects the invitation -> UserInvited wakes and both invitation events suppress without deleting the 5 task events.
        var invite2 = await db.TaskShareInvitations.AsNoTracking().SingleAsync(x => x.InvitedUserId == 2);
        Assert.True((await TaskCollaborationTestServices.TaskShares(db, 2)
            .RespondToInvitationAsync(invite2.Id, accept: false, "Cannot join")).Success);
        await fixture.DrainAsync();
        Assert.Equal(5L, await fixture.CountAsync("events"));
        Assert.Equal(0, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "awaiting_consent"));
        Assert.Equal(2, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "suppressed"));

        // 3. Owner invites user 3 and then cancels -> cancelled invitation suppresses without deleting the 5 task events.
        Assert.True((await ownerShares.InviteUserToTask(new()
        {
            TaskRequestId = task.Id, Username = "pg-user3", Permission = TaskPermission.View
        })).Success);
        await fixture.DrainAsync();
        Assert.Equal(5L, await fixture.CountAsync("events"));

        var invite3 = await db.TaskShareInvitations.AsNoTracking().SingleAsync(x => x.InvitedUserId == 3);
        task = await db.TaskRequests.AsNoTracking().SingleAsync();
        Assert.True((await ownerShares.CancelInvitationAsync(invite3.Id, task.Version)).Success);
        await fixture.DrainAsync();
        Assert.Equal(5L, await fixture.CountAsync("events"));
        Assert.Equal(0, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "awaiting_consent"));
        Assert.Equal(4, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "suppressed"));
        Assert.DoesNotContain("InvitationRejected", await fixture.EventTypesAsync(task.Id));
        Assert.DoesNotContain("InvitationCancelled", await fixture.EventTypesAsync(task.Id));
        Assert.Contains("task.plan.snapshot", await fixture.EventTypesAsync(task.Id));
        Assert.Contains("task.activity.TaskCreated", await fixture.EventTypesAsync(task.Id));
    }

    [PostgreSqlFact]
    public async Task Delegated_workspace_task_holds_initial_events_until_unanimous_consent_and_expires_unconsented_holds()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions { ConsentWaitHours = 24 });
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace
        {
            Name = "Collaborative analytics workspace",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Member, IsActive = true },
                new WorkspaceMember { UserId = 3, Role = WorkspaceRole.Member, IsActive = true }
            ]
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        var created1 = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new WorkspaceTaskCreateDto
        {
            Title = "Delegated task 1", Description = "Requires collaborative consent", Category = "ML",
            Priority = TaskPriority.High, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
            MlConsentGranted = true, AssigneeUserId = 2
        }, 1));
        var task1Id = created1.Id!.Value;

        var created2 = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new WorkspaceTaskCreateDto
        {
            Title = "Delegated task 2", Description = "Will expire awaiting consent", Category = "ML",
            Priority = TaskPriority.Medium, MlConsentGranted = true, AssigneeUserId = 3
        }, 1));
        var task2Id = created2.Id!.Value;

        // Before collaborative-1.0 is granted, zero events enter Analytics and none are permanently suppressed.
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("events"));
        Assert.Equal(10, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "awaiting_consent"));
        Assert.Equal(0, await db.AnalyticsOutboxMessages.CountAsync(x => x.ProcessingStatus == "suppressed"));

        // Owner grants collaborative-1.0 on task 1 -> wakes task 1 rows, still missing assignee 2 -> remains awaiting_consent with 0 Analytics rows.
        var v1 = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == task1Id)).Version;
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(task1Id, new()
        {
            Granted = true, Version = v1, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
        }, 1)).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("events"));
        Assert.Equal(6, await db.AnalyticsOutboxMessages.CountAsync(x =>
            x.AggregateId == task1Id && x.ProcessingStatus == "awaiting_consent"));

        // A worker takes an awaiting snapshot just before the last grant commits.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "AnalyticsOutboxMessages" SET "NextAttemptAtUtc" = CURRENT_TIMESTAMP
            WHERE "AggregateId" = {task1Id} AND "EventType" = 'task.plan.snapshot'
            """);
        var heldSnapshot = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        var beforeGrant = await fixture.Consent.EvaluateAsync(SafeEvent.Parse(heldSnapshot), default);
        Assert.Equal(ConsentVerdict.AwaitingConsent, beforeGrant.Verdict);
        v1 = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == task1Id)).Version;
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(task1Id, new()
        {
            Granted = true, Version = v1, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
        }, 2)).Success);
        Assert.True(await fixture.Outbox.HoldForConsentAsync(heldSnapshot, task1Id, beforeGrant.ObservedTransitions,
            heldSnapshot.OccurredAtUtc.AddHours(24), default));
        Assert.Equal("pending", await db.AnalyticsOutboxMessages.Where(x => x.EventId == heldSnapshot.EventId)
            .Select(x => x.ProcessingStatus).SingleAsync());

        // All initial creation, snapshot, revision, and assignment events are now claimable.
        await fixture.DrainAsync();
        var deliveredTypes = await fixture.EventTypesAsync(task1Id);
        Assert.Contains("task.activity.TaskCreated", deliveredTypes);
        Assert.Contains("task.plan.snapshot", deliveredTypes);
        Assert.Contains("task.plan.revision", deliveredTypes);
        Assert.Contains("task.activity.UserAssigned", deliveredTypes);
        Assert.Equal(7, deliveredTypes.Count);
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(task2Id));

        // Simulate retention deadline expiry for task 2 without user 3 ever consenting -> expires cleanly to suppressed.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "AnalyticsOutboxMessages"
            SET "OccurredAtUtc" = CURRENT_TIMESTAMP - interval '25 hours',
                "NextAttemptAtUtc" = CURRENT_TIMESTAMP - interval '1 second'
            WHERE "AggregateType" = 'task' AND "AggregateId" = {task2Id}
            """);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(task2Id));
        Assert.Equal(5, await db.AnalyticsOutboxMessages.CountAsync(x =>
            x.AggregateId == task2Id && x.ProcessingStatus == "suppressed"));
    }

    [PostgreSqlFact]
    public async Task Former_participants_removed_members_and_deleted_task_holders_retain_revocation_rights()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        var ownerShares = TaskCollaborationTestServices.TaskShares(db, 1);

        // 1. Personal shared task: user 2 contributes, is removed from task, and can still withdraw collaborative consent.
        Assert.True((await tasks.AddTaskRequestAsync(new()
        {
            Title = "Shared revocation right", Description = "Body", Category = "Tests", MlConsentGranted = true
        }, 1)).Success);
        var personalTaskId = (await db.TaskRequests.AsNoTracking().SingleAsync()).Id;
        Assert.True((await ownerShares.InviteUserToTask(new()
        {
            TaskRequestId = personalTaskId, Username = "pg-user2", Permission = TaskPermission.Edit
        })).Success);
        var inv = await db.TaskShareInvitations.AsNoTracking().SingleAsync();
        Assert.True((await TaskCollaborationTestServices.TaskShares(db, 2).RespondToInvitationAsync(inv.Id, true, null,
            TaskCollaborativeMlConsentEvent.CurrentPolicyVersion)).Success);
        var ver = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == personalTaskId)).Version;
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(personalTaskId, new()
        {
            Granted = true, Version = ver, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
        }, 1)).Success);
        Assert.True((await TaskCollaborationTestServices.Create(db)
            .SendMessageAsync(personalTaskId, 2, "Collaborator message")).Success);
        await fixture.DrainAsync();
        Assert.True(await fixture.CountTaskEventsAsync(personalTaskId) > 0);

        ver = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == personalTaskId)).Version;
        Assert.True((await ownerShares.RemoveParticipantAsync(personalTaskId, 2, ver)).Success);
        var removal = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        Assert.Equal(ClaimedEvent.ParticipantRemoved, removal.EventType);
        Assert.Equal(DeliveryOutcome.Revoked, await fixture.Delivery.ProcessAsync(removal, default));
        Assert.True(await fixture.Outbox.CompleteAsync(removal, false, default));
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(personalTaskId));

        // Unrelated user 3 with no consent history cannot revoke; removed user 2 cannot grant, CAN revoke without knowing current Version.
        Assert.False((await tasks.UpdateCollaborativeMlConsentAsync(personalTaskId, new() { Granted = false }, 3)).Success);
        Assert.False((await tasks.UpdateCollaborativeMlConsentAsync(personalTaskId, new()
        {
            Granted = true, Version = 0, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
        }, 2)).Success);
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(personalTaskId, new() { Granted = false }, 2)).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(personalTaskId));

        // 2. Soft-deleted task: both owner and collaborator can still withdraw consent after DeleteTask.
        Assert.True((await tasks.AddTaskRequestAsync(new()
        {
            Title = "Soft deleted task", Description = "Body", Category = "Tests", MlConsentGranted = true
        }, 1)).Success);
        var deletedTaskId = await db.TaskRequests.AsNoTracking().Where(x => x.Title == "Soft deleted task")
            .Select(x => x.Id).SingleAsync();
        ver = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == deletedTaskId)).Version;
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(deletedTaskId, new()
        {
            Granted = true, Version = ver, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
        }, 1)).Success);
        await fixture.DrainAsync();
        Assert.True(await fixture.CountTaskEventsAsync(deletedTaskId) > 0);

        Assert.True((await tasks.DeleteTask(deletedTaskId, 1)).Success);
        Assert.False((await tasks.UpdateMlConsentAsync(deletedTaskId,
            new() { Granted = true, Version = 0, PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion }, 1)).Success);
        Assert.True((await tasks.UpdateMlConsentAsync(deletedTaskId, new() { Granted = false }, 1)).Success);
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(deletedTaskId, new() { Granted = false }, 1)).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(deletedTaskId));
        Assert.False((await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == deletedTaskId)).MlConsentGranted);
    }

    [PostgreSqlFact]
    public async Task Workspace_member_removal_and_task_deletion_purge_affected_tasks_with_guaranteed_retry()
    {
        await using var fixture = await Fixture.CreateAsync(new WorkerOptions { MaxAttempts = 2 });
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace
        {
            Name = "Removal purge workspace",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Admin, IsActive = true },
                new WorkspaceMember { UserId = 3, Role = WorkspaceRole.Member, IsActive = true }
            ]
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        // Task A: Owned by user 1, user 3 contributes and completes; user 3 is later removed -> must purge Task A.
        var taskA = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new()
        {
            Title = "Collaborative completed workspace task", Description = "Body", Category = "Tests",
            MlConsentGranted = true
        }, 1)).Id!.Value;
        // Task B: Owned by user 2 (Admin), completed, then user 2 is removed -> must purge Task B.
        var taskB = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new()
        {
            Title = "Removed owner workspace task", Description = "Body", Category = "Tests",
            MlConsentGranted = true
        }, 2)).Id!.Value;
        // Task C: Owned solely by user 1, untouched by users 2 and 3 -> must survive removals.
        var taskC = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new()
        {
            Title = "Unaffected owner workspace task", Description = "Body", Category = "Tests",
            MlConsentGranted = true
        }, 1)).Id!.Value;

        Assert.True((await TaskCollaborationTestServices.Create(db).SendMessageAsync(taskA, 3, "Contribution")).Success);
        foreach (var (tid, uid) in new[] { (taskA, 1), (taskA, 3) })
        {
            var v = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == tid)).Version;
            Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(tid, new()
            {
                Granted = true, Version = v, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
            }, uid)).Success);
        }
        var vA = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == taskA)).Version;
        Assert.True((await tasks.CompleteTaskAsync(taskA, new() { Version = vA }, 1)).Success);
        var vB = (await db.TaskRequests.AsNoTracking().SingleAsync(x => x.Id == taskB)).Version;
        Assert.True((await tasks.CompleteTaskAsync(taskB, new() { Version = vB }, 2)).Success);

        await fixture.DrainAsync();
        Assert.True(await fixture.CountTaskEventsAsync(taskA) > 0);
        Assert.True(await fixture.CountTaskEventsAsync(taskB) > 0);
        var unaffectedCount = await fixture.CountTaskEventsAsync(taskC);
        Assert.True(unaffectedCount > 0);

        // Remove user 3 and user 2 from workspace while Analytics DB is temporarily unreachable beyond MaxAttempts = 2.
        var wsOwner = TaskCollaborationTestServices.Workspaces(db, 1);
        var m3 = await db.WorkspaceMembers.AsNoTracking().SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 3);
        var m2 = await db.WorkspaceMembers.AsNoTracking().SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 2);
        Assert.True((await wsOwner.RemoveMemberAsync(workspace.Id, 3, new() { Version = m3.Version })).Success);
        Assert.True((await wsOwner.RemoveMemberAsync(workspace.Id, 2, new() { Version = m2.Version })).Success);

        var unavailable = new NpgsqlConnectionStringBuilder(fixture.Target.ConnectionString) { Database = $"absent_{Guid.NewGuid():N}" };
        await using var offlineConnections = new WorkerConnections(fixture.Source.ConnectionString, unavailable.ConnectionString);
        using var telemetry = new WorkerTelemetry();
        using var offlineWorker = new AnalyticsWorker(fixture.Outbox,
            new EventDelivery(new SourceConsent(offlineConnections), new AnalyticsStore(offlineConnections)),
            telemetry, fixture.Options, NullLogger<AnalyticsWorker>.Instance);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var purges = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default);
            Assert.NotEmpty(purges);
            foreach (var p in purges)
            {
                await offlineWorker.ProcessOneAsync(p, default);
                await MakeRetryDueAsync(db, p.EventId);
            }
        }
        // Scope invalidations never dead-letter on transient target outage; once target recovers, Task A & B are purged while Task C stays intact.
        Assert.Equal(0, await db.AnalyticsOutboxMessages.CountAsync(x =>
            x.EventType == ClaimedEvent.ScopeInvalidated && x.ProcessingStatus == "failed"));

        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(taskA));
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(taskB));
        Assert.Equal(unaffectedCount, await fixture.CountTaskEventsAsync(taskC));

        // Now soft-delete Task C -> high-priority TaskDeleted purges Task C as well.
        Assert.True((await tasks.DeleteTask(taskC, 1)).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountTaskEventsAsync(taskC));
    }

    [PostgreSqlFact]
    public async Task Rapid_revoke_and_regrant_ABA_race_blocks_pre_revocation_and_revoked_window_events_across_workers()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        Assert.True((await tasks.AddTaskRequestAsync(new()
        {
            Title = "ABA race task", Description = "Epoch fencing", Category = "Tests", MlConsentGranted = true
        }, 1)).Success);
        var taskId = (await db.TaskRequests.AsNoTracking().SingleAsync()).Id;
        var collab = TaskCollaborationTestServices.Create(db);
        await fixture.DrainAsync();
        Assert.True(await fixture.CountTaskEventsAsync(taskId) > 0);

        // Event M1 recorded BEFORE revocation while queue is NOT yet drained.
        var m1 = SubTaskWorkflowTests.Data(await collab.SendMessageAsync(taskId, 1, "Before revocation")).Id;

        // Owner revokes 1.0 consent -> R1.
        var v = (await db.TaskRequests.AsNoTracking().SingleAsync()).Version;
        Assert.True((await tasks.UpdateMlConsentAsync(taskId, new() { Granted = false, Version = v }, 1)).Success);

        // Event M2 recorded DURING the revoked window (while MlConsentGranted == false).
        var m2 = SubTaskWorkflowTests.Data(await collab.SendMessageAsync(taskId, 1, "During revoked window")).Id;

        // Owner re-grants 1.0 consent -> G2, then records Event M3 in the new post-regrant epoch.
        v = (await db.TaskRequests.AsNoTracking().SingleAsync()).Version;
        Assert.True((await tasks.UpdateMlConsentAsync(taskId,
            new() { Granted = true, Version = v, PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion }, 1)).Success);
        var m3 = SubTaskWorkflowTests.Data(await collab.SendMessageAsync(taskId, 1, "After re-grant")).Id;

        // A worker can hold the old purge while another delivers new-generation events.
        var delayedPurge = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 1, default));
        Assert.Equal(ClaimedEvent.OwnerRevoked, delayedPurge.EventType);
        using var telemetry = new WorkerTelemetry();
        using var workerA = fixture.Worker(telemetry);
        using var workerB = fixture.Worker(telemetry);
        while (true)
        {
            var batchA = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 2, default);
            var batchB = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 2, default);
            if (batchA.Count == 0 && batchB.Count == 0) break;
            await Task.WhenAll(
                Parallel.ForEachAsync(batchA, async (e, ct) => await workerA.ProcessOneAsync(e, ct)),
                Parallel.ForEachAsync(batchB, async (e, ct) => await workerB.ProcessOneAsync(e, ct)));
        }
        Assert.True(await fixture.CountTaskEventsAsync(taskId) > 2);
        await workerA.ProcessOneAsync(delayedPurge, default);
        Assert.Equal(DeliveryOutcome.Duplicate, await fixture.Delivery.ProcessAsync(delayedPurge, default));

        // Only the re-grant event G2 and post-regrant message M3 may exist in Analytics; creation, M1, and M2 must be suppressed.
        var deliveredPayloads = await fixture.PayloadsAsync(taskId);
        var deliveredMessageIds = deliveredPayloads
            .Select(p => JsonDocument.Parse(p).RootElement)
            .Where(r => r.TryGetProperty("messageId", out _))
            .Select(r => r.GetProperty("messageId").GetInt32())
            .ToList();
        Assert.Equal([m3], deliveredMessageIds);
        Assert.DoesNotContain(m1, deliveredMessageIds);
        Assert.DoesNotContain(m2, deliveredMessageIds);
        Assert.Equal(2L, await fixture.CountTaskEventsAsync(taskId));
    }

    private static async Task SeedTasksAsync(TaskTrackerDbContext db, int count)
    {
        foreach (var id in Enumerable.Range(1, count))
        {
            var task = TestDatabase.Task(id);
            task.MlConsentGranted = true;
            task.MlConsentGrantedAt = DateTime.UtcNow;
            task.MlConsentPolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion;
            db.TaskRequests.Add(task);
        }
        await db.SaveChangesAsync();
    }

    private static Task SeedMessagesAsync(TaskTrackerDbContext db, int count, int taskId = 1, int actorUserId = 1) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content")
            SELECT {taskId}, {actorUserId}, 'private source text' FROM generate_series(1, {count})
            """);

    private static async Task SetCollaborationAsync(TaskTrackerDbContext db, int userId, bool granted)
    {
        var task = await db.TaskRequests.SingleAsync(x => x.Id == 1);
        var result = await TaskCollaborationTestServices.TaskRequests(db).UpdateCollaborativeMlConsentAsync(1,
            new() { Granted = granted, Version = task.Version, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion }, userId);
        Assert.True(result.Success, result.Message);
    }

    private static Task AddAssignmentAuditAsync(TaskTrackerDbContext db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO "TaskActivities" ("TaskRequestId", "ActorUserId", "TargetUserId", "ActivityType")
        VALUES (1, 2, 3, 'UserAssigned')
        """);

    private static Task ExpireLeaseAsync(TaskTrackerDbContext db, Guid eventId) => db.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE "AnalyticsOutboxMessages" SET "LeaseExpiresAtUtc" = CURRENT_TIMESTAMP - interval '1 second' WHERE "EventId" = {eventId}
        """);

    private static Task MakeRetryDueAsync(TaskTrackerDbContext db, Guid eventId) => db.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE "AnalyticsOutboxMessages" SET "NextAttemptAtUtc" = CURRENT_TIMESTAMP WHERE "EventId" = {eventId}
        """);

    internal sealed class Fixture : IAsyncDisposable
    {
        internal PostgreSqlTestDatabase Source { get; }
        internal PostgreSqlTestDatabase Target { get; }
        internal WorkerConnections Connections { get; }
        internal IOptions<WorkerOptions> Options { get; }
        internal OutboxStore Outbox { get; }
        internal SourceConsent Consent { get; }
        internal AnalyticsStore Analytics { get; }
        internal EventDelivery Delivery { get; }

        private Fixture(PostgreSqlTestDatabase source, PostgreSqlTestDatabase target, WorkerOptions options)
        {
            Source = source;
            Target = target;
            Options = Microsoft.Extensions.Options.Options.Create(options);
            Connections = new(source.ConnectionString, target.ConnectionString);
            Outbox = new(Connections, Options);
            Consent = new(Connections, Options);
            Analytics = new(Connections);
            Delivery = new(Consent, Analytics);
        }

        internal static async Task<Fixture> CreateAsync(WorkerOptions? options = null, string? previousMigration = null)
        {
            var source = await PostgreSqlTestDatabase.CreateAsync(previousMigration);
            var target = await PostgreSqlTestDatabase.CreateEmptyAsync();
            var fixture = new Fixture(source, target, options ?? new());
            var assembly = typeof(AnalyticsStore).Assembly;
            var name = Assert.Single(assembly.GetManifestResourceNames(), x => x.EndsWith(".001_analytics_events.sql"));
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            await fixture.ExecuteTargetAsync(await reader.ReadToEndAsync());
            return fixture;
        }

        internal AnalyticsWorker Worker(WorkerTelemetry telemetry) =>
            new(Outbox, Delivery, telemetry, Options, NullLogger<AnalyticsWorker>.Instance);

        internal async Task DrainAsync()
        {
            using var telemetry = new WorkerTelemetry();
            using var worker = Worker(telemetry);
            while (true)
            {
                var claimed = await Outbox.ClaimAsync(Guid.NewGuid(), 50, default);
                if (claimed.Count == 0) break;
                foreach (var item in claimed)
                    await worker.ProcessOneAsync(item, default);
            }
        }

        internal async Task ExecuteTargetAsync(string sql)
        {
            await using var command = Connections.Target.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }

        internal async Task<long> CountAsync(string table)
        {
            await using var command = Connections.Target.CreateCommand($"SELECT count(*) FROM analytics.{table}");
            return (long)(await command.ExecuteScalarAsync())!;
        }

        internal async Task<int> CountTargetTaskLocksAsync()
        {
            await using var command = Connections.Target.CreateCommand("""
                SELECT count(*)::int FROM pg_locks
                WHERE locktype = 'advisory' AND granted AND classid = 1413567553
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """);
            return (int)(await command.ExecuteScalarAsync())!;
        }

        internal async Task<bool> HasBlockedTargetWriterAsync()
        {
            await using var command = Connections.Target.CreateCommand("""
                SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                    AND classid = 1413567559
                    AND database = (SELECT oid FROM pg_database WHERE datname = current_database()))
                """);
            return (bool)(await command.ExecuteScalarAsync())!;
        }

        internal async Task<long> CountTaskEventsAsync(int taskId)
        {
            await using var command = Connections.Target.CreateCommand(
                "SELECT count(*) FROM analytics.events WHERE source_task_id = @task_id");
            command.Parameters.AddWithValue("task_id", taskId);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        internal async Task<List<string>> EventTypesAsync(int taskId)
        {
            await using var command = Connections.Target.CreateCommand(
                "SELECT event_type FROM analytics.events WHERE source_task_id = @task_id ORDER BY source_sequence_no");
            command.Parameters.AddWithValue("task_id", taskId);
            var result = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) result.Add(reader.GetString(0));
            return result;
        }

        internal async Task<List<string>> PayloadsAsync(int taskId)
        {
            await using var command = Connections.Target.CreateCommand(
                "SELECT payload::text FROM analytics.events WHERE source_task_id = @task_id ORDER BY source_sequence_no");
            command.Parameters.AddWithValue("task_id", taskId);
            var result = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) result.Add(reader.GetString(0));
            return result;
        }

        internal async Task<string> PayloadAsync(Guid eventId)
        {
            await using var command = Connections.Target.CreateCommand("SELECT payload::text FROM analytics.events WHERE event_id = @id");
            command.Parameters.AddWithValue("id", eventId);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        public async ValueTask DisposeAsync()
        {
            await Connections.DisposeAsync();
            await Target.DisposeAsync();
            await Source.DisposeAsync();
        }
    }
}
