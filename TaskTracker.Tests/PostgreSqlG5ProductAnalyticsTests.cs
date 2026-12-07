using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Entities.DTOs;
using TaskTracker.ProductAnalytics.Worker;

namespace TaskTracker.Tests;

public class PostgreSqlG5ProductAnalyticsTests
{
    private static IConfiguration BuildConfig(string productAnalyticsConnString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:ProductAnalyticsPostgreSql"] = productAnalyticsConnString,
                ["ProductAnalytics:PseudonymizationSecret"] = "g5-test-hmac-secret-key-at-least-32-chars"
            })
            .Build();

    private static async Task<User> SeedUserAsync(TaskTrackerDbContext db, string email = "g5-user@test.local")
    {
        var user = new User
        {
            FirstName = "G5",
            LastName = "Tester",
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            Email = email,
            PasswordHash = new byte[64],
            PasswordSalt = new byte[128],
            Status = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    [PostgreSqlFact]
    public async Task Product_analytics_schema_applies_verifies_rolls_back_and_rejects_operational_db()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var paDb = await PostgreSqlTestDatabase.CreateEmptyAsync();

        await using var opDataSource = NpgsqlDataSource.Create(opDb.ConnectionString);
        var opMigrator = new ProductAnalyticsSchemaMigrator(opDataSource);
        await Assert.ThrowsAsync<InvalidOperationException>(() => opMigrator.VerifyAsync());

        await using var paDataSource = NpgsqlDataSource.Create(paDb.ConnectionString);
        var paMigrator = new ProductAnalyticsSchemaMigrator(paDataSource);
        await paMigrator.ApplyAsync();
        await paMigrator.VerifyAsync();

        await using (var paCtx = paMigrator.CreateDbContext())
        {
            Assert.False(paCtx.Database.HasPendingModelChanges());
            var applied = (await paCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Contains(applied, m => m.EndsWith("_InitialProductAnalyticsSchema", StringComparison.Ordinal));

            // Rollback EF Core migration to "0" and re-apply
            var efMigrator = paCtx.GetService<IMigrator>();
            await efMigrator.MigrateAsync("0");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => paMigrator.VerifyAsync());
        await paMigrator.ApplyAsync();
        await paMigrator.VerifyAsync();
    }

    [PostgreSqlFact]
    public async Task Store_ingestion_is_idempotent_handles_concurrent_batches_and_retention()
    {
        await using var paDb = await PostgreSqlTestDatabase.CreateEmptyAsync();
        var pooledConnStr = new NpgsqlConnectionStringBuilder(paDb.ConnectionString)
        {
            Pooling = true,
            MaxPoolSize = 16
        }.ConnectionString;
        await using var paDataSource = NpgsqlDataSource.Create(pooledConnStr);
        await new ProductAnalyticsSchemaMigrator(paDataSource).ApplyAsync();

        var store = new ProductAnalyticsStore(paDataSource);
        var eventId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var env = new ProductAnalyticsEnvelope(
            eventId,
            ProductAnalyticsTaxonomy.StreamProductAnalytics,
            "page_view",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion,
            now,
            now,
            "web_client",
            "actor-pseudo-1",
            "session-pseudo-1",
            "corr-1",
            "pa-2026-12",
            """{"route":"/tasks"}""");

        Assert.True(await store.IngestAsync(env));
        Assert.False(await store.IngestAsync(env)); // duplicate ignored via event_receipts

        // Concurrent batch throughput test (100 distinct events across 10 workers)
        var envelopes = Enumerable.Range(0, 100).Select(i => new ProductAnalyticsEnvelope(
            Guid.NewGuid(),
            ProductAnalyticsTaxonomy.StreamProductAnalytics,
            "feature_used",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion,
            now.AddMilliseconds(-i),
            now,
            "web_client",
            $"actor-{i % 5}",
            $"session-{i % 5}",
            $"corr-{i}",
            "pa-2026-12",
            """{"feature":"task_filter"}""")).ToList();

        var sw = Stopwatch.StartNew();
        using var gate = new SemaphoreSlim(10);
        var results = await Task.WhenAll(envelopes.Select(async e =>
        {
            await gate.WaitAsync();
            try
            {
                return await store.IngestAsync(e);
            }
            finally
            {
                gate.Release();
            }
        }));
        sw.Stop();

        Assert.All(results, Assert.True);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"100 concurrent inserts took {sw.Elapsed.TotalMilliseconds}ms");

        // Security audit stream goes to security_audit_events, never events
        var secId = Guid.NewGuid();
        Assert.True(await store.IngestAsync(new ProductAnalyticsEnvelope(
            secId,
            ProductAnalyticsTaxonomy.StreamSecurityAudit,
            "consent_updated",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion,
            now,
            now,
            "api_server",
            "actor-pseudo-1",
            null,
            "corr-sec",
            "pa-2026-12",
            """{"consentGranted":"true"}""")));

        await using var conn = await paDataSource.OpenConnectionAsync();
        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM product_analytics.events", conn))
        {
            Assert.Equal(101L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }
        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM product_analytics.security_audit_events", conn))
        {
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }

        // Retention hook (0 means disabled; >0 executes and records retention_runs)
        await store.RunRetentionHookAsync(0);
        await store.RunRetentionHookAsync(365);
        await using (var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM product_analytics.retention_runs", conn))
        {
            Assert.Equal(1L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }
    }

    [PostgreSqlFact]
    public async Task Consent_events_are_append_only_and_gate_client_ingestion()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var paDb = await PostgreSqlTestDatabase.CreateEmptyAsync();

        await using var opCtx = new TaskTrackerDbContext(
            new DbContextOptionsBuilder<TaskTrackerDbContext>().UseNpgsql(opDb.ConnectionString).Options);
        var user = await SeedUserAsync(opCtx);

        var manager = new ProductAnalyticsManager(
            opCtx,
            BuildConfig(paDb.ConnectionString),
            NullLogger<ProductAnalyticsManager>.Instance);

        // Default is opt-out (false)
        var initial = await manager.GetConsentAsync(user.Id);
        Assert.True(initial.Success);
        Assert.False(initial.Data!.Granted);

        var rejectedBatch = await manager.IngestBatchAsync(user.Id, new ProductAnalyticsIngestBatchDto
        {
            Events =
            [
                new ProductAnalyticsEventInputDto
                {
                    EventId = Guid.NewGuid(),
                    Stream = ProductAnalyticsTaxonomy.StreamProductAnalytics,
                    EventType = "page_view",
                    SchemaVersion = ProductAnalyticsTaxonomy.CurrentSchemaVersion,
                    OccurredAtUtc = DateTime.UtcNow,
                    Source = "web_client",
                    Properties = new() { ["route"] = "/tasks" }
                }
            ]
        });
        Assert.True(rejectedBatch.Success);
        Assert.Equal(0, rejectedBatch.Data!.AcceptedCount);
        Assert.Equal(1, rejectedBatch.Data.RejectedNoConsentCount);
        Assert.Equal(0, await opCtx.ProductAnalyticsOutboxMessages.CountAsync());

        // Grant consent -> outbox accepts events
        var updated = await manager.UpdateConsentAsync(user.Id, new UpdateProductAnalyticsConsentDto
        {
            Granted = true,
            PolicyVersion = UserProductAnalyticsConsentEvent.CurrentPolicyVersion
        });
        Assert.True(updated.Success);
        Assert.True(updated.Data!.Granted);

        var acceptedBatch = await manager.IngestBatchAsync(user.Id, new ProductAnalyticsIngestBatchDto
        {
            Events =
            [
                new ProductAnalyticsEventInputDto
                {
                    EventId = Guid.NewGuid(),
                    Stream = ProductAnalyticsTaxonomy.StreamProductAnalytics,
                    EventType = "page_view",
                    SchemaVersion = ProductAnalyticsTaxonomy.CurrentSchemaVersion,
                    OccurredAtUtc = DateTime.UtcNow,
                    Source = "web_client",
                    SessionId = "sess-abc",
                    Properties = new() { ["route"] = "/tasks" }
                }
            ]
        });
        Assert.True(acceptedBatch.Success);
        Assert.Equal(1, acceptedBatch.Data!.AcceptedCount);
        Assert.Equal(0, acceptedBatch.Data.RejectedNoConsentCount);
        Assert.True(await opCtx.ProductAnalyticsOutboxMessages.CountAsync() >= 1);

        // PostgreSQL append-only trigger (SQLSTATE 55000) blocks UPDATE and DELETE on UserProductAnalyticsConsentEvents
        var updateEx = await Assert.ThrowsAsync<PostgresException>(() =>
            opCtx.Database.ExecuteSqlRawAsync("""UPDATE "UserProductAnalyticsConsentEvents" SET "Granted" = FALSE"""));
        Assert.Equal("55000", updateEx.SqlState);

        var deleteEx = await Assert.ThrowsAsync<PostgresException>(() =>
            opCtx.Database.ExecuteSqlRawAsync("""DELETE FROM "UserProductAnalyticsConsentEvents" """));
        Assert.Equal("55000", deleteEx.SqlState);
    }

    [PostgreSqlFact]
    public async Task Admin_summary_queries_dau_workflows_and_api_percentiles()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var paDb = await PostgreSqlTestDatabase.CreateEmptyAsync();
        await using var paDataSource = NpgsqlDataSource.Create(paDb.ConnectionString);
        await new ProductAnalyticsSchemaMigrator(paDataSource).ApplyAsync();

        var store = new ProductAnalyticsStore(paDataSource);
        var now = DateTime.UtcNow;

        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamProductAnalytics, "page_view",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now.AddMinutes(-5), now, "web_client",
            "actor-1", "sess-1", "c1", "pa-2026-12", """{"route":"/tasks"}"""));

        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamTaskWorkflows, "task_created",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now.AddMinutes(-4), now, "api_server",
            "actor-1", null, "c2", null, """{"outcome":"created"}"""));

        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamTaskWorkflows, "task_completed",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now.AddMinutes(-3), now, "api_server",
            "actor-1", null, "c3", null, """{"outcome":"completed"}"""));

        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamSystemPerformance, "api_request_completed",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now.AddMinutes(-2), now, "api_server",
            "actor-1", null, "c4", null, """{"durationMs":"42","statusCode":"200"}"""));

        await using var opCtx = new TaskTrackerDbContext(
            new DbContextOptionsBuilder<TaskTrackerDbContext>().UseNpgsql(opDb.ConnectionString).Options);

        var manager = new ProductAnalyticsManager(
            opCtx,
            BuildConfig(paDb.ConnectionString),
            NullLogger<ProductAnalyticsManager>.Instance);

        var summary = await manager.GetAdminSummaryAsync(now.AddHours(-1), now.AddMinutes(5));
        Assert.True(summary.Success);
        Assert.True(summary.Data!.ProductAnalyticsStoreConfigured);
        Assert.Equal(1, summary.Data.DailyActiveUsers);
        Assert.Equal(1, summary.Data.PageViewCount);
        Assert.Equal(1, summary.Data.TasksCreated);
        Assert.Equal(1, summary.Data.TasksCompleted);
        Assert.Equal(1, summary.Data.ApiRequestCount);
        Assert.Equal(42, summary.Data.ApiLatencyP50Ms);
    }

    [PostgreSqlFact]
    public async Task Operational_migration_supports_up_down_up_roundtrip()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var opCtx = new TaskTrackerDbContext(
            new DbContextOptionsBuilder<TaskTrackerDbContext>().UseNpgsql(opDb.ConnectionString).Options);

        var before = (await opCtx.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.True(before.Count >= 2);
        var previous = before[^2];

        await opCtx.GetService<IMigrator>().MigrateAsync(previous);
        await opCtx.Database.MigrateAsync();

        var applied = await opCtx.Database.GetAppliedMigrationsAsync();
        Assert.Contains("20261206193140_AddPhaseG5ProductAnalyticsOutboxAndConsent", applied);
    }

    [PostgreSqlFact]
    public async Task EmitSessionEndedAsync_respects_consent_and_deduplicates_per_session()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var opCtx = new TaskTrackerDbContext(
            new DbContextOptionsBuilder<TaskTrackerDbContext>().UseNpgsql(opDb.ConnectionString).Options);

        var user = await SeedUserAsync(opCtx, "session-end@test.local");
        var manager = new ProductAnalyticsManager(
            opCtx,
            BuildConfig("Host=localhost;Database=unused"),
            NullLogger<ProductAnalyticsManager>.Instance);

        var sessionWithoutConsent = Guid.NewGuid();
        await manager.EmitSessionEndedAsync(user.Id, sessionWithoutConsent, "explicit_logout");
        Assert.Equal(0, await opCtx.ProductAnalyticsOutboxMessages.CountAsync(x => x.EventType == "session_ended"));

        // Grant consent
        var consentRes = await manager.UpdateConsentAsync(user.Id, new UpdateProductAnalyticsConsentDto
        {
            Granted = true,
            PolicyVersion = UserProductAnalyticsConsentEvent.CurrentPolicyVersion
        });
        Assert.True(consentRes.Success);

        var sessionWithConsent = Guid.NewGuid();
        await manager.EmitSessionEndedAsync(user.Id, sessionWithConsent, "explicit_logout");
        await manager.EmitSessionEndedAsync(user.Id, sessionWithConsent, "explicit_logout");

        var rows = await opCtx.ProductAnalyticsOutboxMessages
            .AsNoTracking()
            .Where(x => x.EventType == "session_ended")
            .ToListAsync();
        Assert.Single(rows);
        Assert.Equal(ProductAnalyticsTaxonomy.ComputePseudonym("g5-test-hmac-secret-key-at-least-32-chars", "session", sessionWithConsent.ToString("D")),
            rows[0].SessionPseudonym);
        Assert.Contains("explicit_logout", rows[0].PayloadJson);
    }

    [PostgreSqlFact]
    public async Task Consent_withdrawal_suppresses_pending_outbox_and_blocks_inflight_worker_ingestion()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var paDb = await PostgreSqlTestDatabase.CreateEmptyAsync();
        await using var opCtx = new TaskTrackerDbContext(
            new DbContextOptionsBuilder<TaskTrackerDbContext>().UseNpgsql(opDb.ConnectionString).Options);
        await using var paDataSource = NpgsqlDataSource.Create(paDb.ConnectionString);
        await new ProductAnalyticsSchemaMigrator(paDataSource).ApplyAsync();

        var user = await SeedUserAsync(opCtx, "withdraw@test.local");
        var manager = new ProductAnalyticsManager(opCtx, BuildConfig(paDb.ConnectionString), NullLogger<ProductAnalyticsManager>.Instance);

        await manager.UpdateConsentAsync(user.Id, new UpdateProductAnalyticsConsentDto
        {
            Granted = true,
            PolicyVersion = UserProductAnalyticsConsentEvent.CurrentPolicyVersion
        });

        var pendingId = Guid.NewGuid();
        var ingest = await manager.IngestBatchAsync(user.Id, new ProductAnalyticsIngestBatchDto
        {
            Events =
            [
                new ProductAnalyticsEventInputDto
                {
                    EventId = pendingId,
                    Stream = ProductAnalyticsTaxonomy.StreamProductAnalytics,
                    EventType = "page_view",
                    SchemaVersion = ProductAnalyticsTaxonomy.CurrentSchemaVersion,
                    OccurredAtUtc = DateTime.UtcNow.AddSeconds(-5),
                    Source = "web_client",
                    SessionId = "s-withdraw",
                    Properties = new Dictionary<string, string?> { ["route"] = "/tasks" }
                }
            ]
        });
        Assert.Equal(1, ingest.Data!.AcceptedCount);

        // Withdraw consent while event is still Pending in outbox
        await manager.UpdateConsentAsync(user.Id, new UpdateProductAnalyticsConsentDto
        {
            Granted = false,
            PolicyVersion = UserProductAnalyticsConsentEvent.CurrentPolicyVersion
        });

        var outboxRow = await opCtx.ProductAnalyticsOutboxMessages.AsNoTracking().SingleAsync(x => x.EventId == pendingId);
        Assert.Equal(ProductAnalyticsOutboxMessage.StatusDead, outboxRow.DeliveryStatus);
        Assert.Equal(ProductAnalyticsOutboxMessage.SuppressedReasonConsentWithdrawn, outboxRow.LastError);

        // Also verify downstream worker blocks an already-published in-flight optional event after consent_updated=false
        var store = new ProductAnalyticsStore(paDataSource);
        var actorPseudo = outboxRow.ActorPseudonym!;
        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamSecurityAudit, "consent_updated",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, DateTime.UtcNow, DateTime.UtcNow,
            "api_server", actorPseudo, null, null, null, """{"consentGranted":"false","policyVersion":"product-analytics-1.0"}"""));

        var blocked = await store.IngestAsync(new ProductAnalyticsEnvelope(
            pendingId, ProductAnalyticsTaxonomy.StreamProductAnalytics, "page_view",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, DateTime.UtcNow.AddSeconds(-5), DateTime.UtcNow,
            "web_client", actorPseudo, "sess-p", null, "product-analytics-1.0", """{"route":"/tasks"}"""));
        Assert.False(blocked);

        await using var conn = await paDataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM product_analytics.events WHERE event_id = @id", conn);
        cmd.Parameters.AddWithValue("id", pendingId);
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);

        // Re-grant consent later must NOT allow replay of events from the previously withdrawn period
        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamSecurityAudit, "consent_updated",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, DateTime.UtcNow.AddSeconds(5), DateTime.UtcNow.AddSeconds(5),
            "api_server", actorPseudo, null, null, null, """{"consentGranted":"true","policyVersion":"product-analytics-1.0"}"""));

        var replayId = Guid.NewGuid();
        var replayBlocked = await store.IngestAsync(new ProductAnalyticsEnvelope(
            replayId, ProductAnalyticsTaxonomy.StreamProductAnalytics, "page_view",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, DateTime.UtcNow.AddSeconds(-4), DateTime.UtcNow.AddSeconds(6),
            "web_client", actorPseudo, "sess-p", null, "product-analytics-1.0", """{"route":"/tasks"}"""));
        Assert.False(replayBlocked);

        // Out-of-order delivery: optional event arrives BEFORE consent_updated=false -> fenced on withdrawal arrival
        var raceId = Guid.NewGuid();
        var raceAt = DateTime.UtcNow.AddSeconds(10);
        Assert.True(await store.IngestAsync(new ProductAnalyticsEnvelope(
            raceId, ProductAnalyticsTaxonomy.StreamProductAnalytics, "page_view",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, raceAt, raceAt,
            "web_client", actorPseudo, "sess-race", null, "product-analytics-1.0", """{"route":"/tasks"}""")));
        Assert.True(await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamSecurityAudit, "consent_updated",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, raceAt.AddSeconds(1), raceAt.AddSeconds(1),
            "api_server", actorPseudo, null, null, null, """{"consentGranted":"false","policyVersion":"product-analytics-1.0"}""")));

        await using var raceCmd = new NpgsqlCommand("SELECT COUNT(*) FROM product_analytics.events WHERE event_id = @id", conn);
        raceCmd.Parameters.AddWithValue("id", raceId);
        Assert.Equal(0L, (long)(await raceCmd.ExecuteScalarAsync())!);
    }

    [PostgreSqlFact]
    public async Task G54_admin_intelligence_validates_ranges_excludes_system_from_active_users_and_marks_immature_cohorts()
    {
        await using var opDb = await PostgreSqlTestDatabase.CreateAsync();
        await using var paDb = await PostgreSqlTestDatabase.CreateEmptyAsync();
        await using var opCtx = new TaskTrackerDbContext(
            new DbContextOptionsBuilder<TaskTrackerDbContext>().UseNpgsql(opDb.ConnectionString).Options);
        await using var paDataSource = NpgsqlDataSource.Create(paDb.ConnectionString);
        await new ProductAnalyticsSchemaMigrator(paDataSource).ApplyAsync();

        var store = new ProductAnalyticsStore(paDataSource);
        var now = DateTime.UtcNow;

        // System performance event must NOT count toward active users
        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamSystemPerformance, "api_request_completed",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now, now, "api_server",
            "sys-only-actor", null, null, null, """{"durationMs":"12","statusCode":"200","endpointCategory":"Health.Get"}"""));

        // Consented product_analytics actor today (immature cohort)
        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamProductAnalytics, "feature_opened",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now.AddMinutes(-2), now, "web_client",
            "active-actor-1", "sess-a1", null, "product-analytics-1.0", """{"feature":"create_task"}"""));
        await store.IngestAsync(new ProductAnalyticsEnvelope(
            Guid.NewGuid(), ProductAnalyticsTaxonomy.StreamProductAnalytics, "feature_used",
            ProductAnalyticsTaxonomy.CurrentSchemaVersion, now.AddMinutes(-1), now, "web_client",
            "active-actor-1", "sess-a1", null, "product-analytics-1.0", """{"feature":"create_task"}"""));

        var manager = new ProductAnalyticsManager(opCtx, BuildConfig(paDb.ConnectionString), NullLogger<ProductAnalyticsManager>.Instance);

        // Date range validation
        var badRange = await manager.GetAdminEngagementAsync(now, now.AddDays(-1));
        Assert.False(badRange.Success);

        var engagement = await manager.GetAdminEngagementAsync(now.AddDays(-7), now.AddMinutes(5));
        Assert.True(engagement.Success);
        Assert.Equal(1, engagement.Data!.DailyActiveUsers);
        Assert.Equal(1, engagement.Data.ConsentedActiveUsers);

        var retention = await manager.GetAdminRetentionAsync(now.AddDays(-7), now.AddMinutes(5));
        Assert.True(retention.Success);
        var todayCohort = Assert.Single(retention.Data!.Cohorts);
        Assert.False(todayCohort.Day1Mature);
        Assert.Null(todayCohort.Day1Retention);

        var funnels = await manager.GetAdminFunnelsAsync(now.AddDays(-7), now.AddMinutes(5), 14);
        Assert.True(funnels.Success);
        var featFunnel = funnels.Data!.Funnels.Single(f => f.FunnelKey == "feature_engagement");
        Assert.Equal(1, featFunnel.Steps[0].UniqueUsers);
        Assert.Equal(1, featFunnel.Steps[1].UniqueUsers);
    }
}
