using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Analytics.Worker;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using Xunit.Abstractions;
using Fixture = TaskTracker.Tests.PostgreSqlAnalyticsWorkerTests.Fixture;

namespace TaskTracker.Tests;

public class PostgreSqlKnowledgeCheckpointTests(ITestOutputHelper output)
{
    [PostgreSqlFact]
    public async Task Checkpoint_freezes_visibility_across_late_commits_delivery_retry_and_missing_source_ack()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var initial = await store.CaptureAsync(scope);

        await using var slower = fixture.Source.CreateContext();
        await using var uncommitted = await slower.Database.BeginTransactionAsync();
        await AddMessagesAsync(slower, scope.TaskId, 1);
        await AddMessagesAsync(db, scope.TaskId, 1);
        var newer = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default));
        var beforeDelivery = await store.CaptureAsync(scope);
        Assert.Equal(initial.EventSetSha256, beforeDelivery.EventSetSha256);
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(newer, default));
        // The worker has committed its target transaction. The source acknowledgement has yet to happen.
        var afterDelivery = await store.CaptureAsync(scope);
        var online = await store.ReadAsync(scope, afterDelivery.CheckpointId);
        var observed = Assert.Single(Events(online), e => e.EventId == newer.EventId);
        Assert.True(observed.AvailableAtUtc > beforeDelivery.KnowledgeCutoffUtc);
        Assert.True(observed.AvailableAtUtc <= afterDelivery.KnowledgeCutoffUtc);
        Assert.Equal(DeliveryOutcome.Duplicate, await fixture.Delivery.ProcessAsync(newer, default));
        Assert.True(await fixture.Outbox.CompleteAsync(newer, false, default));

        await uncommitted.CommitAsync();
        var older = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default));
        Assert.True(older.SequenceNo < newer.SequenceNo);
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(older, default));
        var latest = await store.CaptureAsync(scope);
        var latestPrefix = await store.ReadAsync(scope, latest.CheckpointId);
        Assert.Contains(Events(latestPrefix), e => e.EventId == older.EventId && e.AvailableAtUtc > afterDelivery.KnowledgeCutoffUtc);
        Assert.Equal(observed.AvailableAtUtc, Assert.Single(Events(latestPrefix), e => e.EventId == newer.EventId).AvailableAtUtc);
        Assert.Equal(JsonSerializer.Serialize(online), JsonSerializer.Serialize(await store.ReadAsync(scope, afterDelivery.CheckpointId)));
        Assert.DoesNotContain(Events(await store.ReadAsync(scope, beforeDelivery.CheckpointId)), e => e.EventId == older.EventId || e.EventId == newer.EventId);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.ReadAsync(scope, latest.CheckpointId, beforeDelivery.KnowledgeCutoffUtc));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.ReadAsync(scope with { RequesterUserId = 2 }, latest.CheckpointId));
    }

    [PostgreSqlFact]
    public async Task Target_and_checkpoint_commit_failures_publish_no_available_event_or_partial_checkpoint()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        await AddMessagesAsync(db, scope.TaskId, 1);
        var item = Assert.Single(await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default));
        await fixture.ExecuteTargetAsync("""
            CREATE FUNCTION analytics.abort_test_commit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'test deferred commit failure'; END $$;
            CREATE CONSTRAINT TRIGGER abort_target AFTER INSERT ON analytics.events
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION analytics.abort_test_commit();
            """);
        var store = new KnowledgeCheckpointStore(fixture.Connections);
        await Assert.ThrowsAsync<PostgresException>(() => fixture.Delivery.ProcessAsync(item, default));
        var before = await store.CaptureAsync(scope);
        Assert.DoesNotContain(Events(await store.ReadAsync(scope, before.CheckpointId)), e => e.EventId == item.EventId);
        Assert.Equal(before.EventCount, await fixture.CountAsync("event_availability"));

        await fixture.ExecuteTargetAsync("""
            DROP TRIGGER abort_target ON analytics.events;
            CREATE CONSTRAINT TRIGGER abort_checkpoint AFTER INSERT ON analytics.knowledge_checkpoint_events
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION analytics.abort_test_commit();
            """);
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(item, default));
        await Assert.ThrowsAsync<PostgresException>(() => store.CaptureAsync(scope));
        Assert.Equal(1L, await fixture.CountAsync("knowledge_checkpoints"));
        Assert.Equal(before.EventCount, await fixture.CountAsync("knowledge_checkpoint_events"));
        Assert.Equal(before.EventCount, await fixture.CountAsync("event_availability"));
        await fixture.ExecuteTargetAsync("DROP TRIGGER abort_checkpoint ON analytics.knowledge_checkpoint_events");
        var after = await store.CaptureAsync(scope);
        Assert.Contains(Events(await store.ReadAsync(scope, after.CheckpointId)), e => e.EventId == item.EventId);
    }

    [PostgreSqlFact]
    public async Task Correlation_groups_subtasks_and_revision_order_while_unrelated_simultaneous_events_are_ambiguous()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var child = SubTaskWorkflowTests.Data(await TaskCollaborationTestServices.SubTasks(db).CreateAsync(
            scope.TaskId, SubTaskWorkflowTests.Details(), 1));
        var sameTime = UtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskActivities" ("TaskRequestId", "ActorUserId", "CreatedAt", "ActivityType")
            VALUES ({scope.TaskId}, 1, {sameTime}, 'TaskDetailsUpdated'), ({scope.TaskId}, 1, {sameTime}, 'TaskDetailsUpdated')
            """);
        var revisionTime = sameTime.AddMilliseconds(1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskPlanningRevisions" ("TaskRequestId", "RevisionNumber", "ChangedByUserId", "ChangedAt",
                "Title", "Description", "Category", "Priority")
            VALUES ({scope.TaskId}, 3, 1, {revisionTime}, 'Task', 'Test', 'Test', 'Low')
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskPlanningRevisions" ("TaskRequestId", "RevisionNumber", "ChangedByUserId", "ChangedAt",
                "Title", "Description", "Category", "Priority")
            VALUES ({scope.TaskId}, 2, 1, {revisionTime}, 'Task', 'Test', 'Test', 'Medium')
            """);
        await fixture.DrainAsync();

        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var checkpoint = await store.CaptureAsync(scope);
        var prefix = await store.ReadAsync(scope, checkpoint.CheckpointId);
        Assert.Empty(prefix.HistoryFlags);
        var childTransaction = Assert.Single(prefix.Transactions,
            t => t.Events.Any(e => e.EventType == "subtask.activity.TaskCreated"));
        Assert.Collection(childTransaction.Events,
            e => { Assert.Equal("subtask.activity.TaskCreated", e.EventType); Assert.Equal(0, e.Order); },
            e => { Assert.Equal("subtask.plan.snapshot", e.EventType); Assert.Equal(child.Id, e.AggregateId); });
        var simultaneous = Assert.Single(prefix.Transactions,
            t => t.Events.Any(e => e.EventType == "task.activity.TaskDetailsUpdated"));
        Assert.Equal(2, simultaneous.Events.Count);
        Assert.All(simultaneous.Events, e => { Assert.True(e.OrderAmbiguous); Assert.Null(e.Order); });
        var revisions = prefix.Transactions.Where(t => t.Events.Any(e => e.OccurredAtUtc == revisionTime)).ToArray();
        Assert.Equal(2, revisions.Length);
        Assert.All(revisions, t => Assert.False(t.OrderAmbiguous));
        Assert.Equal([2, 3], revisions.SelectMany(t => t.Events).Select(e => e.Payload.GetProperty("revisionNumber").GetInt32()));
    }

    [PostgreSqlFact]
    public async Task Future_domain_time_is_filtered_and_known_subtasks_with_no_initial_events_are_marked()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var child = SubTaskWorkflowTests.Data(await TaskCollaborationTestServices.SubTasks(db).CreateAsync(
            scope.TaskId, SubTaskWorkflowTests.Details(), 1));
        await fixture.DrainAsync();
        await using (var remove = fixture.Connections.Target.CreateCommand("""
            DELETE FROM analytics.events WHERE aggregate_type = 'subtask' AND aggregate_id = @child
                AND event_type = 'subtask.plan.snapshot'
            """))
        {
            remove.Parameters.AddWithValue("child", child.Id);
            await remove.ExecuteNonQueryAsync();
        }
        var future = UtcNow().AddHours(1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content", "CreatedAt")
            VALUES ({scope.TaskId}, 1, 'synthetic later domain time', {future})
            """);
        await fixture.DrainAsync();
        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var checkpoint = await store.CaptureAsync(scope);
        var prefix = await store.ReadAsync(scope, checkpoint.CheckpointId);
        Assert.Equal(checkpoint.EventCount - 1, Events(prefix).Count());
        Assert.Contains("missing_or_unverified_subtask_start", prefix.HistoryFlags);
        Assert.Equal([child.Id], prefix.SubtasksWithMissingStart);
        Assert.DoesNotContain(Events(prefix), e => e.OccurredAtUtc == future);
        Assert.Contains(Events(await store.ReadAsync(scope, checkpoint.CheckpointId, future)), e => e.OccurredAtUtc == future);

        var legacy = TestDatabase.Task(0);
        legacy.MlConsentGranted = true;
        legacy.MlConsentGrantedAt = legacy.CreatedAt;
        legacy.MlConsentPolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion;
        db.TaskRequests.Add(legacy);
        await db.SaveChangesAsync();
        await AddMessagesAsync(db, legacy.Id, 1);
        await fixture.DrainAsync();
        var legacyScope = new KnowledgeScope(1, legacy.Id);
        var legacyCheckpoint = await store.CaptureAsync(legacyScope);
        Assert.Contains("legacy_missing_source_task_snapshot",
            (await store.ReadAsync(legacyScope, legacyCheckpoint.CheckpointId)).HistoryFlags);
    }

    [PostgreSqlFact]
    public async Task Revocation_regrant_and_soft_delete_prevent_reusing_existing_checkpoint_ids()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var old = await store.CaptureAsync(scope);
        await SetOwnerConsentAsync(db, scope.TaskId, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, old.CheckpointId));
        await SetOwnerConsentAsync(db, scope.TaskId, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, old.CheckpointId));
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("knowledge_checkpoint_events"));
        await AddMessagesAsync(db, scope.TaskId, 1);
        await fixture.DrainAsync();
        var current = await store.CaptureAsync(scope);
        Assert.Single(Events(await store.ReadAsync(scope, current.CheckpointId)));
        Assert.Contains("missing_task_creation", (await store.ReadAsync(scope, current.CheckpointId)).HistoryFlags);

        var deleted = await TaskCollaborationTestServices.TaskRequests(db).DeleteTask(scope.TaskId, 1);
        Assert.True(deleted.Success, deleted.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, current.CheckpointId));
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("event_availability"));
    }

    [PostgreSqlFact]
    public async Task Workspace_scope_invalidation_closes_a_checkpoint_before_target_purge()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace
        {
            Name = "Checkpoint workspace",
            Members = [new() { UserId = 1, Role = WorkspaceRole.Owner }, new() { UserId = 2, Role = WorkspaceRole.Member },
                new() { UserId = 3, Role = WorkspaceRole.Member }]
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        var manager = TaskCollaborationTestServices.TaskRequests(db);
        var created = SubTaskWorkflowTests.Data(await manager.AddWorkspaceTaskAsync(workspace.Id, new()
            { Title = "Checkpoint fixture", Description = "Details", Category = "Tests", MlConsentGranted = true }, 1));
        var taskId = created.Id!.Value;
        Assert.True((await TaskCollaborationTestServices.Create(db).SendMessageAsync(taskId, 2, "A contribution")).Success);
        foreach (var actor in new[] { 1, 2 })
        {
            var version = await VersionAsync(db, taskId);
            Assert.True((await manager.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = version, Granted = true, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion },
                actor)).Success);
        }
        await fixture.DrainAsync();
        var scope = new KnowledgeScope(1, taskId, workspace.Id);
        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var checkpoint = await store.CaptureAsync(scope);
        Assert.True(checkpoint.EventCount > 0);
        var viewerScope = scope with { RequesterUserId = 3 };
        var viewerCheckpoint = await store.CaptureAsync(viewerScope);
        var viewer = await db.WorkspaceMembers.AsNoTracking().SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 3);
        var workspaces = TaskCollaborationTestServices.Workspaces(db, 1);
        Assert.True((await workspaces.RemoveMemberAsync(workspace.Id, 3, new() { Version = viewer.Version })).Success);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(viewerScope, viewerCheckpoint.CheckpointId));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "WorkspaceMembers" SET "IsActive" = true, "RemovedAt" = NULL, "JoinedAt" = clock_timestamp()
            WHERE "Id" = {viewer.Id}
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(viewerScope, viewerCheckpoint.CheckpointId));
        Assert.Equal(viewerCheckpoint.EventSetSha256, (await store.CaptureAsync(viewerScope)).EventSetSha256);

        var member = await db.WorkspaceMembers.AsNoTracking().SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 2);
        Assert.True((await workspaces.RemoveMemberAsync(workspace.Id, 2,
            new() { Version = member.Version })).Success);
        Assert.Equal(checkpoint.EventCount * 3L, await fixture.CountAsync("knowledge_checkpoint_events"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, checkpoint.CheckpointId));
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("knowledge_checkpoint_events"));
    }

    [PostgreSqlFact]
    public async Task Capture_waits_for_source_revocation_and_fails_closed_on_either_database_outage()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var good = await store.CaptureAsync(scope);
        var absent = new NpgsqlConnectionStringBuilder(fixture.Source.ConnectionString)
            { Database = $"missing_{Guid.NewGuid():N}" }.ConnectionString;
        await using (var sourceDown = new WorkerConnections(absent, fixture.Target.ConnectionString))
            await Assert.ThrowsAsync<PostgresException>(() => new KnowledgeCheckpointStore(sourceDown).CaptureAsync(scope));
        await using (var targetDown = new WorkerConnections(fixture.Source.ConnectionString, absent))
            await Assert.ThrowsAsync<PostgresException>(() => new KnowledgeCheckpointStore(targetDown).CaptureAsync(scope));
        Assert.Equal(1L, await fixture.CountAsync("knowledge_checkpoints"));
        Assert.Equal(good.EventCount, Events(await store.ReadAsync(scope, good.CheckpointId)).Count());

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "TaskRequests" SET "MlConsentGranted" = false, "MlConsentRevokedAt" = CURRENT_TIMESTAMP
            WHERE "Id" = {scope.TaskId}
            """);
        var capture = store.CaptureAsync(scope);
        await using var observer = fixture.Source.CreateContext();
        using var observerTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await observer.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()
                AND wait_event_type = 'Lock' AND query LIKE '%FOR NO KEY UPDATE%') AS "Value"
            """).SingleAsync(observerTimeout.Token))
        {
            Assert.False(capture.IsCompleted, "Checkpoint must wait for the source consent writer.");
            await Task.Delay(40, observerTimeout.Token);
        }
        await tx.CommitAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => capture);
        Assert.Equal(1L, await fixture.CountAsync("knowledge_checkpoints"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, good.CheckpointId));
    }

    [PostgreSqlFact]
    public async Task Large_history_replays_deterministically_and_migration_rollback_preserves_analytics_events()
    {
        await using var fixture = await OpenAsync(new WorkerOptions { BatchSize = 1000, Concurrency = 4, PollMilliseconds = 100 });
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        await AddMessagesAsync(db, scope.TaskId, 1024);
        using var telemetry = new WorkerTelemetry();
        using var worker = fixture.Worker(telemetry);
        await worker.StartAsync(default);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (await fixture.CountTaskEventsAsync(scope.TaskId) < 1028)
                await Task.Delay(100, deadline.Token);
        }
        finally { await worker.StopAsync(default); }

        var store = new KnowledgeCheckpointStore(fixture.Connections);
        var timer = Stopwatch.StartNew();
        var checkpoint = await store.CaptureAsync(scope);
        var capturedMs = timer.ElapsedMilliseconds;
        timer.Restart();
        var prefix = await store.ReadAsync(scope, checkpoint.CheckpointId);
        output.WriteLine($"Events={checkpoint.EventCount} CaptureMs={capturedMs} ReadMs={timer.ElapsedMilliseconds}");
        Assert.Equal(1027, checkpoint.EventCount); // Three creation events. The owner grant is a control event.
        Assert.Equal(checkpoint.EventCount, Events(prefix).Count());
        Assert.Equal(JsonSerializer.Serialize(prefix), JsonSerializer.Serialize(await store.ReadAsync(scope, checkpoint.CheckpointId)));
        Assert.All(Events(prefix).Where(e => e.EventType == "task.discussion.message_created"), e => Assert.True(e.OrderAmbiguous));

        await fixture.ExecuteTargetAsync(await MigrationAsync("002_knowledge_checkpoints.down.sql"));
        Assert.Equal(1028L, await fixture.CountTaskEventsAsync(scope.TaskId));
        await fixture.ExecuteTargetAsync(await MigrationAsync("002_knowledge_checkpoints.sql"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, checkpoint.CheckpointId));
        Assert.Equal(checkpoint.EventSetSha256, (await store.CaptureAsync(scope)).EventSetSha256);
    }

    private static IEnumerable<PrefixEvent> Events(EventPrefix prefix) => prefix.Transactions.SelectMany(t => t.Events);

    private static DateTime UtcNow()
    {
        var now = DateTime.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private static async Task<Fixture> OpenAsync(WorkerOptions? options = null)
    {
        var fixture = await Fixture.CreateAsync(options);
        await fixture.ExecuteTargetAsync(await MigrationAsync("002_knowledge_checkpoints.sql"));
        return fixture;
    }

    private static async Task<string> MigrationAsync(string name)
    {
        var assembly = typeof(KnowledgeCheckpointStore).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(
            Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("." + name, StringComparison.Ordinal)))!);
        return await reader.ReadToEndAsync();
    }

    private static async Task<KnowledgeScope> CreateTaskAsync(Fixture fixture, TaskTrackerDbContext db)
    {
        var created = await TaskCollaborationTestServices.TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
            { Title = "Checkpoint fixture", Description = "Details", Category = "Tests", MlConsentGranted = true }, 1);
        Assert.True(created.Success, created.Message);
        var id = await db.TaskRequests.Select(t => t.Id).SingleAsync();
        await fixture.DrainAsync();
        return new(1, id);
    }

    private static Task AddMessagesAsync(TaskTrackerDbContext db, int taskId, int count) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content")
            SELECT {taskId}, 1, 'checkpoint fixture' FROM generate_series(1, {count})
            """);

    private static Task<long> VersionAsync(TaskTrackerDbContext db, int taskId) =>
        db.TaskRequests.Where(t => t.Id == taskId).Select(t => t.Version).SingleAsync();

    private static async Task SetOwnerConsentAsync(TaskTrackerDbContext db, int taskId, bool granted)
    {
        var response = await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(taskId,
            new() { Version = await VersionAsync(db, taskId), Granted = granted }, 1);
        Assert.True(response.Success, response.Message);
    }
}
