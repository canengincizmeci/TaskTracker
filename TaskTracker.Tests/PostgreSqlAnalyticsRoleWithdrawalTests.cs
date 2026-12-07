using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskTracker.Analytics.Worker;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Tests;

public class PostgreSqlAnalyticsRoleWithdrawalTests
{
    [PostgreSqlFact]
    public async Task Collaborative_and_owner_consent_withdrawals_succeed_and_block_replay_under_restricted_production_roles()
    {
        await using var fixture = await RestrictedRoleFixture.CreateAsync();

        // 1. Seed a collaborative workspace task with owner and participant, both granting consent.
        int taskId;
        int ownerId;
        await using (var db = fixture.AdminSourceContext())
        {
            var owner = new User
            {
                FirstName = "Owner",
                LastName = "User",
                Email = "owner-role-test@example.test",
                UserName = "owner-role-test",
                NormalizedUserName = "OWNER-ROLE-TEST",
                PasswordHash = [1],
                PasswordSalt = [2],
                Status = true,
                IsVerified = true
            };
            var participant = new User
            {
                FirstName = "Collab",
                LastName = "User",
                Email = "collab-role-test@example.test",
                UserName = "collab-role-test",
                NormalizedUserName = "COLLAB-ROLE-TEST",
                PasswordHash = [1],
                PasswordSalt = [2],
                Status = true,
                IsVerified = true
            };
            db.Users.AddRange(owner, participant);
            await db.SaveChangesAsync();
            ownerId = owner.Id;

            var joinedAt = DateTime.UtcNow.AddMinutes(-10);
            var ws = new Workspace
            {
                Name = "Restricted Role WS",
                Members =
                [
                    new WorkspaceMember { UserId = owner.Id, Role = WorkspaceRole.Owner, IsActive = true, JoinedAt = joinedAt },
                    new WorkspaceMember { UserId = participant.Id, Role = WorkspaceRole.Member, IsActive = true, JoinedAt = joinedAt }
                ]
            };
            db.Workspaces.Add(ws);
            await db.SaveChangesAsync();

            var created = await TaskCollaborationTestServices.TaskRequests(db).AddWorkspaceTaskAsync(ws.Id, new WorkspaceTaskCreateDto
            {
                Title = "Restricted Role Consent Task",
                Description = "Verify least-privilege withdrawal",
                Category = "Tests",
                Priority = TaskPriority.Medium,
                MlConsentGranted = true
            }, owner.Id);
            Assert.True(created.Success, created.Message);
            taskId = created.Data!.Id!.Value;

            var subtask = await TaskCollaborationTestServices.SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
            {
                Title = "Child Work",
                Description = "Verify withdrawal for a restricted-role subtask participant.",
                AssigneeUserIds = [participant.Id]
            }, owner.Id);
            Assert.True(subtask.Success, subtask.Message);

            var task = await db.TaskRequests.SingleAsync(t => t.Id == taskId);
            var ownerCollabGrant = await TaskCollaborationTestServices.TaskRequests(db)
                .UpdateCollaborativeMlConsentAsync(taskId, new()
                {
                    Granted = true, Version = task.Version, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
                }, owner.Id);
            Assert.True(ownerCollabGrant.Success, ownerCollabGrant.Message);

            var partCollabGrant = await TaskCollaborationTestServices.TaskRequests(db)
                .UpdateCollaborativeMlConsentAsync(taskId, new()
                {
                    Granted = true, Version = task.Version, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion
                }, participant.Id);
            Assert.True(partCollabGrant.Success, partCollabGrant.Message);

            // Generate a normal operational event after consent is active.
            var update = await TaskCollaborationTestServices.TaskRequests(db).UpdateTask(new()
            {
                Id = taskId, Version = task.Version, Title = task.Title, Category = task.Category,
                Description = "Updated operational task plan", Priority = task.Priority
            }, owner.Id);
            Assert.True(update.Success, update.Message);
        }

        // 2. Drain outbox using ONLY the restricted source and target roles.
        await fixture.DrainWithRestrictedRolesAsync();

        var initialEventCount = await fixture.CountTargetAsync("events", "WHERE source_task_id = @id", taskId);
        var initialObjectCount = await fixture.CountTargetAsync("event_objects");
        Assert.True(initialEventCount > 0);
        Assert.True(initialObjectCount > 0);

        // Capture a KnowledgeCheckpoint (admin/owner) so event_availability and knowledge_checkpoint_events reference the events.
        var checkpointStore = new KnowledgeCheckpointStore(fixture.AdminConnections);
        var checkpoint = await checkpointStore.CaptureAsync(new KnowledgeScope(ownerId, taskId));
        Assert.True(await fixture.CountTargetAsync("event_availability") > 0);
        Assert.True(await fixture.CountTargetAsync("knowledge_checkpoint_events") > 0);

        // Record one delivered event ID for replay testing after withdrawal.
        Guid deliveredEventId;
        await using (var db = fixture.AdminSourceContext())
        {
            deliveredEventId = await db.AnalyticsOutboxMessages
                .Where(x => x.AggregateId == taskId && x.ProcessingStatus == "delivered" &&
                            x.EventType == "task.activity.TaskDetailsUpdated")
                .Select(x => x.EventId)
                .FirstAsync();
        }

        // 3. Withdraw participant collaborative consent through the supported service workflow.
        await using (var db = fixture.AdminSourceContext())
        {
            var partId = await db.Users.Where(u => u.UserName == "collab-role-test").Select(u => u.Id).SingleAsync();
            var taskVersion = await db.TaskRequests.Where(t => t.Id == taskId).Select(t => t.Version).SingleAsync();
            var revoke = await TaskCollaborationTestServices.TaskRequests(db)
                .UpdateCollaborativeMlConsentAsync(taskId, new() { Granted = false, Version = taskVersion }, partId);
            Assert.True(revoke.Success, revoke.Message);
        }

        // 4. Process the withdrawal using ONLY the restricted source and target roles.
        await fixture.DrainWithRestrictedRolesAsync();

        // 5. Verify deletion, cascade, receipt fence, checkpoint invalidation, and worker health/outbox state.
        Assert.Equal(0L, await fixture.CountTargetAsync("events", "WHERE source_task_id = @id", taskId));
        Assert.Equal(0L, await fixture.CountTargetAsync("event_objects"));
        Assert.Equal(0L, await fixture.CountTargetAsync("event_availability"));
        Assert.Equal(0L, await fixture.CountTargetAsync("knowledge_checkpoint_events"));

        Assert.True(await fixture.CountTargetAsync("event_receipts", "WHERE disposition = 'delivered'") > 0);
        Assert.Equal(1L, await fixture.CountTargetAsync("event_receipts",
            "WHERE disposition = 'revoked' AND revoked_task_id = @id", taskId));
        Assert.False(await fixture.RestrictedOutbox.HasFailedWithdrawalAsync(default));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            checkpointStore.ReadAsync(new KnowledgeScope(ownerId, taskId), checkpoint.CheckpointId));

        // 6. Attempt replay of the previously permitted outbox event under restricted roles.
        await using (var db = fixture.AdminSourceContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "AnalyticsOutboxMessages"
                SET "ProcessingStatus" = 'pending', "NextAttemptAtUtc" = clock_timestamp()
                WHERE "EventId" = {deliveredEventId}
                """);
        }
        await fixture.DrainWithRestrictedRolesAsync();

        Assert.Equal(0L, await fixture.CountTargetAsync("events", "WHERE source_task_id = @id", taskId));
        Assert.Equal(0L, await fixture.CountTargetAsync("event_objects"));

        // 7. Also verify owner consent revocation under restricted roles.
        await using (var db = fixture.AdminSourceContext())
        {
            var task = await db.TaskRequests.AsNoTracking().SingleAsync(t => t.Id == taskId);
            var ownerRevoke = await TaskCollaborationTestServices.TaskRequests(db)
                .UpdateMlConsentAsync(taskId, new() { Granted = false, Version = task.Version }, ownerId);
            Assert.True(ownerRevoke.Success, ownerRevoke.Message);
        }
        await fixture.DrainWithRestrictedRolesAsync();

        Assert.False(await fixture.RestrictedOutbox.HasFailedWithdrawalAsync(default));
        Assert.Equal(2L, await fixture.CountTargetAsync("event_receipts",
            "WHERE disposition = 'revoked' AND revoked_task_id = @id", taskId));
    }

    private sealed class RestrictedRoleFixture : IAsyncDisposable
    {
        private readonly PostgreSqlTestDatabase source;
        private readonly PostgreSqlTestDatabase target;
        private readonly string sourceRole;
        private readonly string targetRole;

        internal WorkerConnections AdminConnections { get; }
        internal WorkerConnections RestrictedConnections { get; }
        internal OutboxStore RestrictedOutbox { get; }
        internal AnalyticsStore RestrictedAnalytics { get; }
        internal EventDelivery RestrictedDelivery { get; }
        internal IOptions<WorkerOptions> Options { get; }

        private RestrictedRoleFixture(PostgreSqlTestDatabase source, PostgreSqlTestDatabase target,
            string sourceRole, string targetRole, string restrictedSourceCs, string restrictedTargetCs)
        {
            this.source = source;
            this.target = target;
            this.sourceRole = sourceRole;
            this.targetRole = targetRole;
            Options = Microsoft.Extensions.Options.Options.Create(new WorkerOptions());
            AdminConnections = new(source.ConnectionString, target.ConnectionString);
            RestrictedConnections = new(restrictedSourceCs, restrictedTargetCs);
            RestrictedOutbox = new(RestrictedConnections, Options);
            var consent = new SourceConsent(RestrictedConnections, Options);
            RestrictedAnalytics = new(RestrictedConnections);
            RestrictedDelivery = new(consent, RestrictedAnalytics);
        }

        internal TaskTrackerDbContext AdminSourceContext() => new(new DbContextOptionsBuilder<TaskTrackerDbContext>()
            .UseNpgsql(source.ConnectionString).Options);

        internal static async Task<RestrictedRoleFixture> CreateAsync()
        {
            var source = await PostgreSqlTestDatabase.CreateAsync();
            var target = await PostgreSqlTestDatabase.CreateEmptyAsync();

            var suffix = Guid.NewGuid().ToString("N")[..10];
            var sourceRole = $"tt_test_src_{suffix}";
            var targetRole = $"tt_test_tgt_{suffix}";
            var pw = $"P_{Guid.NewGuid():N}";

            // Create strictly unprivileged, non-superuser, non-owner roles.
            await using (var adminSrc = new NpgsqlConnection(source.ConnectionString))
            {
                await adminSrc.OpenAsync();
                await ExecAsync(adminSrc, $"""
                    CREATE ROLE "{sourceRole}" LOGIN PASSWORD '{pw}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
                    REVOKE CONNECT ON DATABASE "{adminSrc.Database}" FROM PUBLIC;
                    GRANT CONNECT ON DATABASE "{adminSrc.Database}" TO "{sourceRole}";
                    """);

                var prodGrants = await File.ReadAllTextAsync(FindRepoFile("deploy/production-worker-grants.sql"));
                var grantsSql = ExtractSourceGrants(prodGrants, sourceRole);
                await ExecAsync(adminSrc, grantsSql);
            }

            // Apply 001, 002, 003 target SQL as owner, then apply exact deploy/analytics-worker-target-grants.sql.
            await using (var adminTgt = new NpgsqlConnection(target.ConnectionString))
            {
                await adminTgt.OpenAsync();
                foreach (var sqlFile in new[]
                {
                    "TaskTracker.Analytics.Worker/Sql/001_analytics_events.sql",
                    "TaskTracker.Analytics.Worker/Sql/002_knowledge_checkpoints.sql",
                    "TaskTracker.Analytics.Worker/Sql/003_dataset_lineage.sql"
                })
                {
                    await ExecAsync(adminTgt, await File.ReadAllTextAsync(FindRepoFile(sqlFile)));
                }

                await ExecAsync(adminTgt, $"""
                    CREATE ROLE "{targetRole}" LOGIN PASSWORD '{pw}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
                    REVOKE CONNECT ON DATABASE "{adminTgt.Database}" FROM PUBLIC;
                    GRANT CONNECT ON DATABASE "{adminTgt.Database}" TO "{targetRole}";
                    """);

                var targetGrants = await File.ReadAllTextAsync(FindRepoFile("deploy/analytics-worker-target-grants.sql"));
                var targetGrantsSql = string.Join('\n', targetGrants.Split('\n')
                    .Where(l => !l.TrimStart().StartsWith("\\set", StringComparison.OrdinalIgnoreCase)))
                    .Replace("tasktracker_analytics_target", $"\"{targetRole}\"");
                await ExecAsync(adminTgt, targetGrantsSql);
            }

            var srcBuilder = new NpgsqlConnectionStringBuilder(source.ConnectionString) { Username = sourceRole, Password = pw };
            var tgtBuilder = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Username = targetRole, Password = pw };

            return new RestrictedRoleFixture(source, target, sourceRole, targetRole,
                srcBuilder.ConnectionString, tgtBuilder.ConnectionString);
        }

        private static string ExtractSourceGrants(string sql, string sourceRole)
        {
            var statements = Regex.Split(sql, @";\s*\r?\n")
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s) && !s.StartsWith("\\set", StringComparison.OrdinalIgnoreCase)
                    && !s.Equals("BEGIN", StringComparison.OrdinalIgnoreCase) && !s.Equals("COMMIT", StringComparison.OrdinalIgnoreCase));

            var kept = new List<string>();
            foreach (var stmt in statements)
            {
                if (stmt.StartsWith("GRANT USAGE ON SCHEMA public", StringComparison.OrdinalIgnoreCase))
                {
                    kept.Add($"GRANT USAGE ON SCHEMA public TO \"{sourceRole}\";");
                }
                else if (stmt.Contains("tasktracker_analytics_source", StringComparison.Ordinal))
                {
                    kept.Add(stmt.Replace("tasktracker_analytics_source", $"\"{sourceRole}\"") + ";");
                }
            }
            return string.Join("\n", kept);
        }

        internal async Task DrainWithRestrictedRolesAsync()
        {
            using var telemetry = new WorkerTelemetry();
            using var worker = new AnalyticsWorker(RestrictedOutbox, RestrictedDelivery, telemetry, Options,
                NullLogger<AnalyticsWorker>.Instance);
            while (true)
            {
                var claimed = await RestrictedOutbox.ClaimAsync(Guid.NewGuid(), 50, default);
                if (claimed.Count == 0) break;
                foreach (var item in claimed)
                    await worker.ProcessOneAsync(item, default);
            }
        }

        internal async Task<long> CountTargetAsync(string table, string where = "", int? id = null)
        {
            await using var cmd = AdminConnections.Target.CreateCommand($"SELECT count(*) FROM analytics.{table} {where}");
            if (id.HasValue) cmd.Parameters.AddWithValue("id", id.Value);
            return (long)(await cmd.ExecuteScalarAsync())!;
        }

        private static async Task ExecAsync(NpgsqlConnection conn, string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync();
        }

        private static string FindRepoFile(string relative)
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null)
            {
                var candidate = Path.Combine(dir, relative);
                if (File.Exists(candidate)) return candidate;
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new FileNotFoundException($"Could not locate repo file: {relative}");
        }

        public async ValueTask DisposeAsync()
        {
            await RestrictedConnections.DisposeAsync();
            await AdminConnections.DisposeAsync();
            var adminCs = source.ConnectionString;
            await target.DisposeAsync();
            await source.DisposeAsync();
            var builder = new NpgsqlConnectionStringBuilder(adminCs) { Database = "postgres" };
            await using var pg = new NpgsqlConnection(builder.ConnectionString);
            await pg.OpenAsync();
            await ExecAsync(pg, $"DROP ROLE IF EXISTS \"{sourceRole}\"; DROP ROLE IF EXISTS \"{targetRole}\";");
        }
    }
}
