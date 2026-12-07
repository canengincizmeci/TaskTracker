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
        var projections = new ProcessProjectionStore(store);
        var initialProjection = await projections.ReadAsync(scope, initial.CheckpointId);
        var temporal = new TemporalFeatureStore(store);
        var initialFeatures = JsonSerializer.Serialize(await temporal.ReadAsync(scope, initial.CheckpointId));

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
        Assert.Equal(JsonSerializer.Serialize(initialProjection),
            JsonSerializer.Serialize(await projections.ReadAsync(scope, initial.CheckpointId)));
        Assert.Equal(initialFeatures, JsonSerializer.Serialize(await temporal.ReadAsync(scope, initial.CheckpointId)));
        Assert.Single(initialProjection.Episodes);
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
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskActivities" ("TaskRequestId", "ActorUserId", "CreatedAt", "ActivityType", "FromStatus", "ToStatus")
            VALUES ({scope.TaskId}, 1, {future}, 'WorkStarted', 'Pending', 'InProgress')
            """);
        await fixture.DrainAsync();
        var workflow = await store.CaptureAsync(scope);
        var projections = new ProcessProjectionStore(store);
        Assert.Equal("unassigned_pending", Assert.Single((await projections.ReadAsync(scope, workflow.CheckpointId)).Stages,
            s => s.IsActive == true).StageType);
        Assert.Equal("in_progress", Assert.Single((await projections.ReadAsync(scope, workflow.CheckpointId, future)).Stages,
            s => s.IsActive == true).StageType);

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
        var projections = new ProcessProjectionStore(store);
        var missing = await projections.ReadAsync(scope, current.CheckpointId);
        Assert.Empty(missing.Episodes);
        Assert.Contains("missing_verified_start", missing.Subjects[0].HistoryQuality);
        var features = new TemporalFeatureStore(store);
        var unknown = Assert.Single((await features.ReadAsync(scope, current.CheckpointId)).Rows);
        Assert.Null(unknown.Deadline.HasOriginalDeadline);
        Assert.Null(unknown.Workflow.TotalElapsedWorkflowSeconds);
        Assert.False(unknown.ModelBEligibility.Eligible);
        await Assert.ThrowsAsync<InvalidOperationException>(() => features.ReadAsync(scope, old.CheckpointId));

        var deleted = await TaskCollaborationTestServices.TaskRequests(db).DeleteTask(scope.TaskId, 1);
        Assert.True(deleted.Success, deleted.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, current.CheckpointId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => projections.ReadAsync(scope, current.CheckpointId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => features.ReadAsync(scope, current.CheckpointId));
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
        var projections = new ProcessProjectionStore(store);
        Assert.Single((await projections.ReadAsync(viewerScope, viewerCheckpoint.CheckpointId)).Episodes);
        var viewer = await db.WorkspaceMembers.AsNoTracking().SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 3);
        var workspaces = TaskCollaborationTestServices.Workspaces(db, 1);
        Assert.True((await workspaces.RemoveMemberAsync(workspace.Id, 3, new() { Version = viewer.Version })).Success);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(viewerScope, viewerCheckpoint.CheckpointId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => projections.ReadAsync(viewerScope, viewerCheckpoint.CheckpointId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TemporalFeatureStore(store).ReadAsync(viewerScope, viewerCheckpoint.CheckpointId));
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => projections.ReadAsync(scope, checkpoint.CheckpointId));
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

        timer.Restart();
        var projections = new ProcessProjectionStore(store);
        var projection = await projections.ReadAsync(scope, checkpoint.CheckpointId);
        var projectionMs = timer.ElapsedMilliseconds;
        Assert.Single(projection.Episodes);
        Assert.Equal("unassigned_pending", Assert.Single(projection.Stages).StageType);
        Assert.Equal(JsonSerializer.Serialize(projection), JsonSerializer.Serialize(await projections.ReadAsync(scope, checkpoint.CheckpointId)));
        output.WriteLine($"ProjectionEvents={checkpoint.EventCount} ProjectionReadMs={projectionMs}");

        var timings = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        using (var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "TaskTracker.Analytics.TemporalFeatures",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => timings[activity.OperationName] = activity.Duration
        })
        {
            ActivitySource.AddActivityListener(listener);
            var features = new TemporalFeatureStore(store);
            var result = await features.ReadAsync(scope, checkpoint.CheckpointId);
            Assert.Equal(0, Assert.Single(result.Rows).Deadline.DueRevisionCount);
            Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(await features.ReadAsync(scope, checkpoint.CheckpointId)));
        }
        output.WriteLine($"TemporalEvents={checkpoint.EventCount} CheckpointVerificationMs={timings["checkpoint_verification"].TotalMilliseconds:F3} " +
            $"ProcessReducerMs={timings["process_projection"].TotalMilliseconds:F3} FeatureExtractionMs={timings["temporal_feature_extraction"].TotalMilliseconds:F3}");

        await fixture.ExecuteTargetAsync(await MigrationAsync("002_knowledge_checkpoints.down.sql"));
        Assert.Equal(1028L, await fixture.CountTaskEventsAsync(scope.TaskId));
        await fixture.ExecuteTargetAsync(await MigrationAsync("002_knowledge_checkpoints.sql"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, checkpoint.CheckpointId));
        Assert.Equal(checkpoint.EventSetSha256, (await store.CaptureAsync(scope)).EventSetSha256);
    }

    [PostgreSqlFact]
    public async Task Process_projection_keeps_personal_episodes_and_subtask_completion_blocker_separate()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        var subTasks = TaskCollaborationTestServices.SubTasks(db);
        var child = SubTaskWorkflowTests.Data(await subTasks.CreateAsync(scope.TaskId, SubTaskWorkflowTests.Details(), 1));
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var store = new ProcessProjectionStore(checkpoints);
        await fixture.DrainAsync();
        var blocked = await checkpoints.CaptureAsync(scope);
        var before = await store.ReadAsync(scope, blocked.CheckpointId);
        Assert.True(before.Subjects[0].BlockedByOpenSubtasks);
        Assert.Equal(2, before.Episodes.Count);
        Assert.False((await tasks.CompleteTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        Assert.True((await subTasks.CompleteAsync(scope.TaskId, child.Id, new() { Version = child.Version }, 1)).Success);

        Assert.True((await tasks.CompleteTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        Assert.True((await tasks.ReopenTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId), Reason = "Follow-up work" }, 1)).Success);
        Assert.True((await tasks.StartTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        Assert.True((await tasks.CancelTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        Assert.True((await tasks.ReopenTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        Assert.True((await tasks.StartTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        Assert.True((await tasks.CompleteTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId) }, 1)).Success);
        await fixture.DrainAsync();
        var complete = await checkpoints.CaptureAsync(scope);
        var after = await store.ReadAsync(scope, complete.CheckpointId);
        Assert.Equal(["completed", "cancelled", "completed"], after.Episodes.Where(e => e.SubjectType == "task").Select(e => e.EndReason));
        Assert.Equal(["created", "reopened", "reopened"], after.Episodes.Where(e => e.SubjectType == "task").Select(e => e.StartReason));
        Assert.Equal("direct", Assert.Single(after.Episodes, e => e.SubjectType == "subtask").CompletionKind);
        Assert.Equal(2, after.Stages.Count(s => s.StageType == "in_progress"));
        Assert.False(after.Subjects[0].BlockedByOpenSubtasks);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await store.ReadAsync(scope, blocked.CheckpointId)));
        var temporal = new TemporalFeatureStore(checkpoints);
        var early = (await temporal.ReadAsync(scope, blocked.CheckpointId)).Rows;
        Assert.Equal(2, early.Count);
        Assert.True(early[0].Workflow.IsBlockedBySubtasks);
        Assert.Null(early[1].Workflow.IsBlockedBySubtasks);
        Assert.True(early[0].ModelBEligibility.Eligible);
        Assert.Equal(0, early[0].Workflow.CompletedEpisodeCount);
        var late = (await temporal.ReadAsync(scope, complete.CheckpointId)).Rows[0];
        Assert.Equal(2, late.Workflow.CompletedEpisodeCount);
        Assert.Equal(2, late.Workflow.ReopenCount);
        Assert.True(late.Workflow.TimeInProgressSeconds > 0);
        Assert.Null(late.Workflow.CurrentStageAgeSeconds);
        Assert.False(late.ModelCEligibility.Eligible);

        var childVersion = await db.SubTasks.Where(s => s.Id == child.Id).Select(s => s.Version).SingleAsync();
        // Use a separate editable parent episode before deleting the completed child.
        Assert.True((await tasks.ReopenTaskAsync(scope.TaskId, new() { Version = await VersionAsync(db, scope.TaskId), Reason = "Follow-up work" }, 1)).Success);
        Assert.True((await subTasks.DeleteAsync(scope.TaskId, child.Id, new() { Version = childVersion }, 1)).Success);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, complete.CheckpointId));
        await fixture.DrainAsync();
        var deleted = await store.ReadAsync(scope, (await checkpoints.CaptureAsync(scope)).CheckpointId);
        Assert.DoesNotContain(deleted.Episodes, e => e.SubjectType == "subtask");
        Assert.Contains("subject_deleted", deleted.Subjects[1].HistoryQuality);
    }

    [PostgreSqlFact]
    public async Task Process_projection_groups_reassignment_and_links_multiple_review_cycles_without_future_decisions()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace { Name = "Projection", Members =
            [new() { UserId = 1, Role = WorkspaceRole.Owner }, new() { UserId = 2, Role = WorkspaceRole.Member }] };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        var task = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new()
            { Title = "Delegated task", Description = "Details", Category = "Tests", MlConsentGranted = true }, 1));
        var taskId = task.Id!.Value;
        var scope = new KnowledgeScope(1, taskId, workspace.Id);
        Task<long> Version() => VersionAsync(db, taskId);
        Assert.True((await tasks.AssignTaskAsync(taskId, new() { Version = await Version(), AssigneeUserId = 1 }, 1)).Success);
        Assert.True((await tasks.StartTaskAsync(taskId, new() { Version = await Version() }, 1)).Success);
        Assert.True((await tasks.AssignTaskAsync(taskId, new() { Version = await Version(), AssigneeUserId = 2 }, 1)).Success);
        Assert.True((await tasks.StartTaskAsync(taskId, new() { Version = await Version() }, 2)).Success);
        foreach (var actor in new[] { 1, 2 })
            Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = await Version(), Granted = true, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion },
                actor)).Success);
        async Task<int> Submit() => SubTaskWorkflowTests.Data(await tasks.SubmitAsync(taskId,
            new() { Version = await Version(), Content = "Excluded submission text" }, 2)).Id;
        async Task Review(int submission, TaskReviewDecision decision) =>
            Assert.True((await tasks.ReviewAsync(taskId, submission, new()
            { Version = await Version(), Decision = decision, Feedback = "Excluded review text" }, 1)).Success);

        var first = await Submit();
        await fixture.DrainAsync();
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var store = new ProcessProjectionStore(checkpoints);
        var reviewing = await checkpoints.CaptureAsync(scope);
        var before = await store.ReadAsync(scope, reviewing.CheckpointId);
        Assert.Equal("in_review", Assert.Single(before.Stages, s => s.IsActive == true).StageType);
        Assert.Null(Assert.Single(before.Submissions).Decision);
        Assert.Equal(["initial_unassigned", "first_assignment", "reassigned"], before.Assignments.Select(a => a.Reason));
        Assert.True(before.Assignments[^1].ResponsibilityReset);
        Assert.Equal("owner_assigned", before.Assignments[1].Responsibility);

        await Review(first, TaskReviewDecision.ChangesRequested);
        await Review(await Submit(), TaskReviewDecision.ChangesRequested);
        await Review(await Submit(), TaskReviewDecision.Approved);
        Assert.True((await tasks.ReopenTaskAsync(taskId, new() { Version = await Version(), Reason = "Follow-up work" }, 1)).Success);
        Assert.True((await tasks.StartTaskAsync(taskId, new() { Version = await Version() }, 2)).Success);
        await Submit();
        Assert.True((await tasks.CancelTaskAsync(taskId, new() { Version = await Version() }, 1)).Success);
        await fixture.DrainAsync();
        var after = await store.ReadAsync(scope, (await checkpoints.CaptureAsync(scope)).CheckpointId);
        Assert.Equal([1, 2, 3, 4], after.Submissions.Select(s => s.SubmissionRevision));
        Assert.Equal(["changes_requested", "changes_requested", "approved", null], after.Submissions.Select(s => s.Decision));
        Assert.Equal(["review_approved", null], after.Episodes.Select(e => e.CompletionKind));
        Assert.Equal(2, after.Stages.Count(s => s.StageType == "rework"));
        Assert.All(after.Stages.Zip(after.Stages.Skip(1)), pair => Assert.True(pair.First.ExitedAtUtc <= pair.Second.EnteredAtUtc));
        Assert.DoesNotContain("Excluded", JsonSerializer.Serialize(after));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await store.ReadAsync(scope, reviewing.CheckpointId)));
        var temporal = new TemporalFeatureStore(checkpoints);
        var early = Assert.Single((await temporal.ReadAsync(scope, reviewing.CheckpointId)).Rows);
        var late = Assert.Single((await temporal.ReadAsync(scope, after.KnowledgeCheckpointId)).Rows);
        Assert.Equal(1, early.Workflow.ReviewCycleCount);
        Assert.Equal(0, early.Workflow.ReworkCycleCount);
        Assert.True(early.Workflow.CurrentStageAgeSeconds >= 0);
        Assert.True(early.ModelCEligibility.Eligible);
        Assert.Equal(4, late.Workflow.ReviewCycleCount);
        Assert.Equal(2, late.Workflow.ReworkCycleCount);
        Assert.Equal(2, late.Workflow.AssignmentChangeCount);
        Assert.True(late.Workflow.TimeInReviewSeconds > 0);
        Assert.True(late.Workflow.TimeInReworkSeconds > 0);
        Assert.True(late.Workflow.TimeAwaitingSubmissionSeconds > 0);
        Assert.True(late.Workflow.TotalElapsedWorkflowSeconds >= late.Workflow.TimeInReviewSeconds +
            late.Workflow.TimeInReworkSeconds + late.Workflow.TimeAwaitingSubmissionSeconds);

        await SetOwnerConsentAsync(db, taskId, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, reviewing.CheckpointId));
        await SetOwnerConsentAsync(db, taskId, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, reviewing.CheckpointId));
    }

    [PostgreSqlFact]
    public async Task Multi_participant_workflow_is_withheld_from_v1_temporal_features_without_leaking_future_membership()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace { Name = "Participant projection", Members =
            [new() { UserId = 1, Role = WorkspaceRole.Owner }, new() { UserId = 2, Role = WorkspaceRole.Member },
                new() { UserId = 3, Role = WorkspaceRole.Member }] };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        var task = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new()
            { Title = "Participant scope", Description = "Details", Category = "Tests", MlConsentGranted = true }, 1));
        var taskId = task.Id!.Value;
        var subTasks = TaskCollaborationTestServices.SubTasks(db);
        var child = SubTaskWorkflowTests.Data(await subTasks.CreateAsync(taskId,
            SubTaskWorkflowTests.Details() with { AssigneeUserId = 2 }, 1));
        SubTaskWorkflowTests.Data(await subTasks.CreateAsync(taskId,
            SubTaskWorkflowTests.Details("Separate prior contribution") with { AssigneeUserId = 3 }, 1));
        foreach (var actor in new[] { 1, 2, 3 })
            Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = await VersionAsync(db, taskId), Granted = true,
                    PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion }, actor)).Success);
        await GrantActiveParticipationConsentAsync(db, subTasks, taskId);
        await fixture.DrainAsync();
        var checkpointStore = new KnowledgeCheckpointStore(fixture.Connections);
        var scope = new KnowledgeScope(1, taskId, workspace.Id);
        var before = await checkpointStore.CaptureAsync(scope);

        child = SubTaskWorkflowTests.Data(await subTasks.SetAssignmentsAsync(taskId, child.Id,
            new() { Version = await db.SubTasks.AsNoTracking().Where(s => s.Id == child.Id).Select(s => s.Version).SingleAsync(), UserIds = [2, 3] }, 1));
        await GrantActiveParticipationConsentAsync(db, subTasks, taskId);
        await fixture.DrainAsync();
        var after = await checkpointStore.CaptureAsync(scope);
        var process = new ProcessProjectionStore(checkpointStore);
        var early = await process.ReadAsync(scope, before.CheckpointId);
        Assert.DoesNotContain("participant_workflow_requires_new_projection", early.HistoryQuality);
        var late = await process.ReadAsync(scope, after.CheckpointId);
        Assert.Contains("participant_workflow_requires_new_projection", late.HistoryQuality);
        var features = await new TemporalFeatureStore(checkpointStore).ReadAsync(scope, after.CheckpointId);
        var row = Assert.Single(features.Rows, x => x.SubjectType == "subtask" && x.SubjectKey == child.Id);
        Assert.False(row.ModelBEligibility.Eligible);
        Assert.False(row.ModelCEligibility.Eligible);
        Assert.Null(row.Workflow.ReviewCycleCount);
    }

    [PostgreSqlFact]
    public async Task Process_projection_links_subtask_reviews_and_rejects_workspace_member_removal_epoch()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace { Name = "Subtask projection", Members =
            [new() { UserId = 1, Role = WorkspaceRole.Owner }, new() { UserId = 2, Role = WorkspaceRole.Member }] };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        var tasks = TaskCollaborationTestServices.TaskRequests(db);
        var subTasks = TaskCollaborationTestServices.SubTasks(db);
        var task = SubTaskWorkflowTests.Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new()
            { Title = "Subtask parent", Description = "Details", Category = "Tests", MlConsentGranted = true }, 1));
        var taskId = task.Id!.Value;
        var scope = new KnowledgeScope(1, taskId, workspace.Id);
        var child = SubTaskWorkflowTests.Data(await subTasks.CreateAsync(taskId, SubTaskWorkflowTests.Details(), 1));
        child = SubTaskWorkflowTests.Data(await subTasks.AssignAsync(taskId, child.Id,
            new() { Version = child.Version, AssigneeUserId = 2 }, 1));
        await GrantActiveParticipationConsentAsync(db, subTasks, taskId);
        child = SubTaskWorkflowTests.Data(await subTasks.StartAsync(taskId, child.Id,
            new() { Version = await db.SubTasks.AsNoTracking().Where(s => s.Id == child.Id).Select(s => s.Version).SingleAsync() }, 2));
        foreach (var actor in new[] { 1, 2 })
            Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = await VersionAsync(db, taskId), Granted = true,
                    PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion }, actor)).Success);

        child = SubTaskWorkflowTests.Data(await subTasks.SubmitAsync(taskId, child.Id,
            new() { Version = child.Version, Content = "Version one" }, 2));
        child = SubTaskWorkflowTests.Data(await subTasks.ReviewAsync(taskId, child.Id, child.CurrentSubmissionId!.Value,
            new() { Version = child.Version, Decision = TaskReviewDecision.Approved }, 1));
        child = SubTaskWorkflowTests.Data(await subTasks.ReopenAsync(taskId, child.Id, new() { Version = child.Version }, 1));
        await GrantActiveParticipationConsentAsync(db, subTasks, taskId);
        child = SubTaskWorkflowTests.Data(await subTasks.StartAsync(taskId, child.Id,
            new() { Version = await db.SubTasks.AsNoTracking().Where(s => s.Id == child.Id).Select(s => s.Version).SingleAsync() }, 2));
        await fixture.DrainAsync();
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var store = new ProcessProjectionStore(checkpoints);
        var before = await checkpoints.CaptureAsync(scope);
        var projection = await store.ReadAsync(scope, before.CheckpointId);
        Assert.Equal("review_approved", projection.Episodes.Single(e => e.SubjectType == "subtask" && e.IsOpen == false).CompletionKind);
        Assert.Equal("approved", Assert.Single(projection.Submissions).Decision);
        Assert.Contains(projection.Stages, s => s.StageType == "awaiting_submission" && s.IsActive == true);

        var member = await db.WorkspaceMembers.AsNoTracking().SingleAsync(m => m.WorkspaceId == workspace.Id && m.UserId == 2);
        Assert.True((await TaskCollaborationTestServices.Workspaces(db, 1)
            .RemoveMemberAsync(workspace.Id, 2, new() { Version = member.Version })).Success);
        var childState = await db.SubTasks.AsNoTracking().SingleAsync(s => s.Id == child.Id);
        Assert.Null(childState.AssigneeUserId);
        Assert.Equal(TaskTracker.Core.Utilities.Enums.TaskStatus.Pending, childState.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, before.CheckpointId));
    }

    [PostgreSqlFact]
    public async Task Process_projection_marks_incomplete_commands_and_same_time_conflicts_without_guessing()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var task = await CreateTaskAsync(fixture, db);
        var child = SubTaskWorkflowTests.Data(await TaskCollaborationTestServices.SubTasks(db)
            .CreateAsync(task.TaskId, SubTaskWorkflowTests.Details(), 1));
        var claimed = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 10, default);
        var create = Assert.Single(claimed, e => e.EventType == "subtask.activity.TaskCreated");
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(create, default));
        Assert.True(await fixture.Outbox.CompleteAsync(create, false, default));
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var store = new ProcessProjectionStore(checkpoints);
        var partial = await checkpoints.CaptureAsync(task);
        var before = await store.ReadAsync(task, partial.CheckpointId);
        Assert.Contains("incomplete_creation_command", before.Subjects[1].HistoryQuality);
        Assert.DoesNotContain(before.Episodes, e => e.SubjectType == "subtask");
        Assert.Null(before.Subjects[0].BlockedByOpenSubtasks);
        foreach (var item in claimed.Where(e => e != create))
        {
            Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(item, default));
            Assert.True(await fixture.Outbox.CompleteAsync(item, false, default));
        }
        var healthy = await store.ReadAsync(task, (await checkpoints.CaptureAsync(task)).CheckpointId);
        Assert.True(healthy.Subjects[0].BlockedByOpenSubtasks);
        Assert.Single(healthy.Episodes, e => e.SubjectType == "subtask" && e.SubjectKey == child.Id);

        var same = UtcNow();
        foreach (var kind in new[] { "TaskCancelled", "TaskCompleted" })
        {
            var next = kind == "TaskCancelled" ? "Cancelled" : "Completed";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "TaskActivities" ("TaskRequestId", "ActorUserId", "CreatedAt", "ActivityType", "FromStatus", "ToStatus")
                VALUES ({task.TaskId}, 1, {same}, {kind}, 'Pending', {next})
                """);
        }
        await fixture.DrainAsync();
        var ambiguous = await store.ReadAsync(task, (await checkpoints.CaptureAsync(task)).CheckpointId);
        Assert.Contains("ambiguous_event_order", ambiguous.Subjects[0].HistoryQuality);
        Assert.Null(Assert.Single(ambiguous.Episodes, e => e.SubjectType == "task").IsOpen);
        Assert.Null(Assert.Single(ambiguous.Stages, s => s.StageType == "unassigned_pending" && s.IsActive == null).ElapsedSeconds);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await store.ReadAsync(task, partial.CheckpointId)));
    }

    [PostgreSqlFact]
    public async Task Temporal_features_distinguish_fixed_revised_removed_and_restored_deadlines()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var initialDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        const int originalOffset = 180;
        var scope = await CreateTaskAsync(fixture, db, initialDate, originalOffset);
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var features = new TemporalFeatureStore(checkpoints);
        var initial = await checkpoints.CaptureAsync(scope);
        var fixedDue = Assert.Single((await features.ReadAsync(scope, initial.CheckpointId)).Rows);
        var expectedInstant = TaskPlanningSnapshot.ComputeOriginalDueAtUtc(initialDate, originalOffset);
        Assert.Equal(expectedInstant, fixedDue.Deadline.OriginalDueAtUtc);
        Assert.Equal(expectedInstant, fixedDue.Deadline.CurrentDueAtPredictionUtc);
        Assert.Equal(0, fixedDue.Deadline.DueRevisionCount);
        Assert.Equal(0m, fixedDue.Deadline.DueExtensionSeconds);
        Assert.True(fixedDue.Deadline.DeadlineSlackSeconds > 0m);
        Assert.False(fixedDue.Deadline.IsOverdueAtPrediction);
        Assert.True(fixedDue.ModelBEligibility.Eligible);
        Assert.True(fixedDue.ModelCEligibility.Eligible);
        var pastDue = await features.ReadAsync(scope, initial.CheckpointId, expectedInstant.AddMicroseconds(1));
        Assert.True(Assert.Single(pastDue.Rows).Deadline.IsOverdueAtPrediction);

        async Task<TemporalFeatureRow> Edit(DateOnly? date, string title, int count)
        {
            Assert.True((await TaskCollaborationTestServices.TaskRequests(db).UpdateTask(new()
            {
                Id = scope.TaskId, Version = await VersionAsync(db, scope.TaskId), Title = title, Description = "Details",
                Category = "Tests", DueDate = date, UtcOffsetMinutes = -240
            }, 1)).Success);
            await fixture.DrainAsync();
            var current = await checkpoints.CaptureAsync(scope);
            var row = Assert.Single((await features.ReadAsync(scope, current.CheckpointId)).Rows);
            Assert.Equal(date, row.Deadline.CurrentDueDateAtPrediction);
            Assert.Equal(count, row.Deadline.DueRevisionCount);
            Assert.Equal(expectedInstant, row.Deadline.OriginalDueAtUtc);
            return row;
        }

        var extended = await Edit(initialDate.AddDays(8), "Deadline extended", 1);
        Assert.Null(extended.Deadline.CurrentDueAtPredictionUtc);
        Assert.Null(extended.Deadline.DueExtensionSeconds);
        Assert.Null(extended.Deadline.DeadlineSlackSeconds);
        Assert.Equal("calendar_date_only", extended.FeatureQuality.CurrentDeadlineAvailability);
        Assert.NotNull(extended.Deadline.LastDueRevisionAtUtc);
        var wording = await Edit(initialDate.AddDays(8), "Only wording changed", 1);
        Assert.Equal(extended.Deadline.LastDueRevisionAtUtc, wording.Deadline.LastDueRevisionAtUtc);
        await Edit(initialDate.AddDays(-3), "Deadline moved earlier", 2);
        var removed = await Edit(null, "Deadline removed", 3);
        Assert.False(removed.Deadline.HasDeadlineAtPrediction);
        Assert.Null(removed.Deadline.IsOverdueAtPrediction);
        Assert.Equal("no_deadline", removed.FeatureQuality.CurrentDeadlineAvailability);
        var restored = await Edit(initialDate, "Deadline restored", 4);
        Assert.Null(restored.Deadline.CurrentDueAtPredictionUtc);
        Assert.Equal(JsonSerializer.Serialize(fixedDue), JsonSerializer.Serialize(Assert.Single(
            (await features.ReadAsync(scope, initial.CheckpointId)).Rows)));
    }

    [PostgreSqlFact]
    public async Task Temporal_features_keep_subtask_deadline_scope_and_refuse_missing_membership()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var original = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);
        var childService = TaskCollaborationTestServices.SubTasks(db);
        var child = SubTaskWorkflowTests.Data(await childService.CreateAsync(scope.TaskId,
            SubTaskWorkflowTests.Details() with { DueDate = original, UtcOffsetMinutes = 120 }, 1));
        child = SubTaskWorkflowTests.Data(await childService.UpdateAsync(scope.TaskId, child.Id, new()
        {
            Version = child.Version, Title = child.Title, Description = child.Description, Priority = child.Priority,
            DueDate = original.AddDays(2)
        }, 1));
        await fixture.DrainAsync();
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var features = new TemporalFeatureStore(checkpoints);
        var checkpoint = await checkpoints.CaptureAsync(scope);
        var result = await features.ReadAsync(scope, checkpoint.CheckpointId);
        Assert.False(result.Rows[0].Deadline.HasOriginalDeadline);
        Assert.False(result.Rows[0].Deadline.HasDeadlineAtPrediction);
        Assert.Null(result.Rows[0].Deadline.OriginalDueAtUtc);
        Assert.Equal("no_deadline", result.Rows[0].FeatureQuality.CurrentDeadlineAvailability);
        Assert.Equal(original, result.Rows[1].Deadline.OriginalDueDate);
        Assert.Null(result.Rows[1].Deadline.OriginalDueAtUtc);
        Assert.Equal(original.AddDays(2), result.Rows[1].Deadline.CurrentDueDateAtPrediction);
        Assert.Equal(1, result.Rows[1].Deadline.DueRevisionCount);
        Assert.Contains("original_due_unverifiable", result.Rows[1].FeatureQuality.Flags);

        await fixture.ExecuteTargetAsync("DELETE FROM analytics.events WHERE event_type = 'subtask.plan.snapshot'");
        await Assert.ThrowsAsync<InvalidOperationException>(() => features.ReadAsync(scope, checkpoint.CheckpointId));
        var missing = (await features.ReadAsync(scope, (await checkpoints.CaptureAsync(scope)).CheckpointId)).Rows[1];
        Assert.Null(missing.Deadline.HasOriginalDeadline);
        Assert.Null(missing.Deadline.OriginalDueDate);
        Assert.Null(missing.Deadline.DueRevisionCount);
        Assert.Equal(original.AddDays(2), missing.Deadline.CurrentDueDateAtPrediction);
        Assert.Contains("deadline_history_incomplete", missing.FeatureQuality.Flags);
        Assert.False(missing.ModelCEligibility.Eligible);
    }

    [PostgreSqlFact]
    public async Task Temporal_features_filter_future_revisions_and_flag_unordered_partial_updates()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var scope = await CreateTaskAsync(fixture, db);
        var future = UtcNow().AddHours(1);
        var date = DateOnly.FromDateTime(future).AddDays(10);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskPlanningRevisions" ("TaskRequestId", "RevisionNumber", "ChangedByUserId", "ChangedAt",
                "Title", "Description", "Category", "Priority", "DueDate")
            VALUES ({scope.TaskId}, 2, 1, {future}, 'Task', 'Test', 'Test', 'Low', {date})
            """);
        await fixture.DrainAsync();
        var checkpoints = new KnowledgeCheckpointStore(fixture.Connections);
        var features = new TemporalFeatureStore(checkpoints);
        var checkpoint = await checkpoints.CaptureAsync(scope);
        var early = Assert.Single((await features.ReadAsync(scope, checkpoint.CheckpointId)).Rows);
        Assert.False(early.Deadline.HasDeadlineAtPrediction);
        Assert.Equal(0, early.Deadline.DueRevisionCount);
        var later = Assert.Single((await features.ReadAsync(scope, checkpoint.CheckpointId, future)).Rows);
        Assert.Equal(date, later.Deadline.CurrentDueDateAtPrediction);
        Assert.Equal(1, later.Deadline.DueRevisionCount);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskActivities" ("TaskRequestId", "ActorUserId", "CreatedAt", "ActivityType")
            VALUES ({scope.TaskId}, 1, {future}, 'TaskDetailsUpdated')
            """);
        await fixture.DrainAsync();
        var ambiguous = Assert.Single((await features.ReadAsync(scope, (await checkpoints.CaptureAsync(scope)).CheckpointId, future)).Rows);
        Assert.Null(ambiguous.Deadline.HasDeadlineAtPrediction);
        Assert.Null(ambiguous.Deadline.DueRevisionCount);
        Assert.Contains("order_ambiguous", ambiguous.FeatureQuality.Flags);
        Assert.True(ambiguous.ModelBEligibility.Eligible);
        Assert.Equal(JsonSerializer.Serialize(later), JsonSerializer.Serialize(Assert.Single(
            (await features.ReadAsync(scope, checkpoint.CheckpointId, future)).Rows)));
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

    private static async Task<KnowledgeScope> CreateTaskAsync(Fixture fixture, TaskTrackerDbContext db,
        DateOnly? dueDate = null, int utcOffsetMinutes = 0)
    {
        var created = await TaskCollaborationTestServices.TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
            { Title = "Checkpoint fixture", Description = "Details", Category = "Tests", MlConsentGranted = true,
                DueDate = dueDate, UtcOffsetMinutes = utcOffsetMinutes }, 1);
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

    private static async Task GrantActiveParticipationConsentAsync(TaskTrackerDbContext db, TaskTracker.Bussiness.Concrete.SubTaskManager subTasks, int taskId)
    {
        var active = await db.SubTaskAssignments.AsNoTracking()
            .Where(a => a.SubTask.TaskRequestId == taskId && a.RemovedAtUtc == null)
            .OrderBy(a => a.Id)
            .ToListAsync();

        foreach (var assignment in active)
        {
            var latest = await db.SubTaskParticipationConsentEvents.AsNoTracking()
                .Where(e => e.SubTaskAssignmentId == assignment.Id && e.ActorUserId == assignment.UserId)
                .OrderByDescending(e => e.Id)
                .FirstOrDefaultAsync();
            if (latest is { Granted: true })
                continue;

            var version = await db.SubTasks.AsNoTracking()
                .Where(s => s.Id == assignment.SubTaskId)
                .Select(s => s.Version)
                .SingleAsync();
            var res = await subTasks.UpdateParticipationConsentAsync(taskId, assignment.SubTaskId, new()
            {
                AssignmentId = assignment.Id,
                Version = version,
                Granted = true,
                PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion
            }, assignment.UserId);
            Assert.True(res.Success, res.Message);
        }
    }

    private static async Task SetOwnerConsentAsync(TaskTrackerDbContext db, int taskId, bool granted)
    {
        var response = await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(taskId,
            new() { Version = await VersionAsync(db, taskId), Granted = granted, PolicyVersion = granted ? TaskMlConsentEvent.CurrentPolicyVersion : null }, 1);
        Assert.True(response.Success, response.Message);
    }
}
