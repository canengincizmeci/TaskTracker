using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Analytics.Worker;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;
using Xunit.Abstractions;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;
using Fixture = TaskTracker.Tests.PostgreSqlAnalyticsWorkerTests.Fixture;

namespace TaskTracker.Tests;

public class PostgreSqlDatasetLineageTests(ITestOutputHelper output)
{
    private const string GitSha = "a433b9500a267f1e215cb4cb4d6668bc7d703181";
    private const string OtherGitSha = "ffffffffffffffffffffffffffffffffffffffff";
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [PostgreSqlFact]
    public async Task Repeated_builds_produce_identical_content_hash_despite_changing_wall_clock_and_build_ids()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var item1 = await SeedTaskAsync(db, offsetMinutes: -330, completionDeltaSeconds: -5);
        var item2 = await SeedTaskAsync(db, offsetMinutes: 180, completionDeltaSeconds: 15, review: true);
        await GrantCollaborationAsync(db, item2.Task.Id);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var scope = new CreationDelayScope(1);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);

        var first = await store.BuildCreationDelayAsync(scope, cutoff);
        await Task.Delay(25);
        var second = await store.BuildCreationDelayAsync(scope, cutoff);

        Assert.NotEqual(first.DatasetBuildId, second.DatasetBuildId);
        Assert.NotEqual(first.Manifest.CreatedAtUtc, second.Manifest.CreatedAtUtc);
        Assert.NotEqual(
            first.Manifest.Checkpoints.Select(c => c.KnowledgeCheckpointId),
            second.Manifest.Checkpoints.Select(c => c.KnowledgeCheckpointId));

        // Deterministic content and payload hashes are unaffected by wall-clock or random build/checkpoint UUIDs.
        Assert.Equal(first.DatasetContentHash, second.DatasetContentHash);
        Assert.Equal(first.Manifest.SourcePayloadHash, second.Manifest.SourcePayloadHash);
        Assert.Equal(2, first.RowCount);
        Assert.Equal(2, second.RowCount);

        var readFirst = await store.ReadCreationDelayAsync(scope, first.DatasetBuildId);
        var readSecond = await store.ReadCreationDelayAsync(scope, second.DatasetBuildId);
        Assert.Equal(readFirst.Rows, readSecond.Rows);

        // Single-task build bound to an explicit pre-captured KnowledgeCheckpoint matches checkpoint EventSetSha256.
        var cpStore = new KnowledgeCheckpointStore(fixture.Connections);
        var taskScope = new KnowledgeScope(1, item1.Task.Id);
        var capturedCheckpoint = await cpStore.CaptureAsync(taskScope);

        var singleScope = new CreationDelayScope(1, TaskId: item1.Task.Id);
        var singleBound = await store.BuildCreationDelayAsync(singleScope, cutoff, capturedCheckpoint.CheckpointId);
        Assert.Equal(capturedCheckpoint.CheckpointId, singleBound.KnowledgeCheckpointId);
        Assert.Equal(capturedCheckpoint.EventSetSha256, singleBound.Manifest.SourceEventMembershipHash);
        Assert.Equal(capturedCheckpoint.EventCount, singleBound.Manifest.SourceEventCount);
        Assert.Single((await store.ReadCreationDelayAsync(singleScope, singleBound.DatasetBuildId)).Rows);
        Assert.True((await store.VerifyAsync(singleScope, singleBound.DatasetBuildId)).IsVerified);
    }

    [PostgreSqlFact]
    public async Task Row_order_is_deterministic_and_dataset_content_changes_update_content_hash()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var t1 = await SeedTaskAsync(db, offsetMinutes: -120, completionDeltaSeconds: -30, priority: TaskPriority.Low);
        var t2 = await SeedTaskAsync(db, offsetMinutes: 0, completionDeltaSeconds: 0, priority: TaskPriority.Medium);
        var t3 = await SeedTaskAsync(db, offsetMinutes: 240, completionDeltaSeconds: 30, priority: TaskPriority.High);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var scope = new CreationDelayScope(1);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var built = await store.BuildCreationDelayAsync(scope, cutoff);
        var read = await store.ReadCreationDelayAsync(scope, built.DatasetBuildId);
        Assert.Equal(3, read.Rows.Count);

        // Shuffling rows in memory still yields the exact same dataset_content_hash as the persisted PostgreSQL build.
        var parameters = new DatasetCanonicalHash.ContentHashParameters(
            "creation_delay_v1", 1, null,
            DatasetLineageVersions.CreationDelayFeatureContract, 1,
            "single_verified_episode_at_cutoff_v1", 1, null, cutoff);
        var descriptors = read.Rows
            .Select(r => new DatasetCanonicalHash.CanonicalRowDescriptor<CreationDelayRow>(
                "task", r.TaskKey, r.PredictionAtUtc, r))
            .Reverse()
            .ToArray();
        var (rehashedReversed, _) = DatasetCanonicalHash.ComputeDatasetContentHash(parameters, descriptors);
        Assert.Equal(built.DatasetContentHash, rehashedReversed);

        // Adding another completed task in a new cohort changes dataset_content_hash.
        await SeedTaskAsync(db, offsetMinutes: 60, completionDeltaSeconds: 45, priority: TaskPriority.High);
        await fixture.DrainAsync();
        var expandedCutoff = Cutoff();
        var expanded = await store.BuildCreationDelayAsync(scope, expandedCutoff);
        Assert.Equal(4, expanded.RowCount);
        Assert.NotEqual(built.DatasetContentHash, expanded.DatasetContentHash);

        // Separate single-task builds with different outcomes also produce distinct dataset_content_hash values.
        var single1 = await store.BuildCreationDelayAsync(new(1, TaskId: t1.Task.Id), cutoff);
        var single3 = await store.BuildCreationDelayAsync(new(1, TaskId: t3.Task.Id), cutoff);
        Assert.NotEqual(single1.DatasetContentHash, single3.DatasetContentHash);
    }

    [PostgreSqlFact]
    public async Task Event_membership_drift_and_payload_mutations_are_detected_and_block_reads()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var taskA = await SeedTaskAsync(db, offsetMinutes: 0, completionDeltaSeconds: 10);
        var taskB = await SeedTaskAsync(db, offsetMinutes: 0, completionDeltaSeconds: -10);
        var taskC = await SeedTaskAsync(db, offsetMinutes: 60, completionDeltaSeconds: 5);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var scopeA = new CreationDelayScope(1, TaskId: taskA.Task.Id);
        var scopeB = new CreationDelayScope(1, TaskId: taskB.Task.Id);
        var scopeC = new CreationDelayScope(1, TaskId: taskC.Task.Id);

        var buildA = await store.BuildCreationDelayAsync(scopeA, cutoff);
        var buildB = await store.BuildCreationDelayAsync(scopeB, cutoff);
        var buildC = await store.BuildCreationDelayAsync(scopeC, cutoff);

        // Events occurring strictly AFTER cutoff must NOT invalidate buildA.
        var afterCutoff = cutoff.AddMinutes(5);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content", "CreatedAt")
            VALUES ({taskA.Task.Id}, 1, 'post-cutoff discussion', {afterCutoff})
            """);
        await fixture.DrainAsync();
        Assert.True((await store.VerifyAsync(scopeA, buildA.DatasetBuildId)).IsVerified);

        // 1) Membership drift: insert a late lifecycle event at <= cutoff into analytics.events.
        var extraEventId = Guid.NewGuid();
        var beforeCutoff = taskA.CreatedAt.AddSeconds(5);
        await using (var cmd = fixture.Connections.Target.CreateCommand("""
            INSERT INTO analytics.event_receipts (event_id, disposition, source_sequence_no)
            VALUES (@id, 'delivered', 999999);
            INSERT INTO analytics.events (event_id, event_type, schema_version, aggregate_type, aggregate_id,
                occurred_at_utc, correlation_id, causation_id, source_task_id, source_sequence_no,
                source_type, source_key, payload)
            VALUES (@id, 'task.activity.WorkStarted', 1, 'task', @task, @occurred, gen_random_uuid(), gen_random_uuid(),
                @task, 999999, 'TaskActivities', '999999',
                jsonb_build_object('taskId', @task, 'activityId', 999999, 'fromStatus', 'Pending', 'toStatus', 'InProgress'));
            INSERT INTO analytics.event_objects (event_id, object_type, object_id, qualifier)
            VALUES (@id, 'task', @task, 'scope');
            """))
        {
            cmd.Parameters.AddWithValue("id", extraEventId);
            cmd.Parameters.AddWithValue("task", taskA.Task.Id);
            cmd.Parameters.AddWithValue("occurred", beforeCutoff);
            await cmd.ExecuteNonQueryAsync();
        }

        var verifyA = await store.VerifyAsync(scopeA, buildA.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.ContentMismatch, verifyA.VerificationStatus);
        Assert.Equal("event_membership_mismatch", verifyA.InvalidationReason);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.BuildCreationDelayAsync(scopeA, cutoff, buildA.KnowledgeCheckpointId));
        Assert.False(verifyA.Checks.SourceEventMembershipValid);
        Assert.False(verifyA.Checks.EventMembershipHashValid);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scopeA, buildA.DatasetBuildId));

        // 2) Payload mutation on taskB (modifying scalar field in analytics.events.payload).
        await using (var cmd = fixture.Connections.Target.CreateCommand("""
            UPDATE analytics.events
            SET payload = jsonb_set(payload, '{initialTitleLength}', '777')
            WHERE source_task_id = @task AND event_type = 'task.plan.snapshot'
            """))
        {
            cmd.Parameters.AddWithValue("task", taskB.Task.Id);
            await cmd.ExecuteNonQueryAsync();
        }

        var verifyB = await store.VerifyAsync(scopeB, buildB.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.ContentMismatch, verifyB.VerificationStatus);
        Assert.Equal("source_payload_hash_mismatch", verifyB.InvalidationReason);
        Assert.False(verifyB.Checks.SourcePayloadHashValid);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scopeB, buildB.DatasetBuildId));

        // 3) Payload mutation on taskC: injecting an unexpected property into analytics.events.payload.
        await using (var cmd = fixture.Connections.Target.CreateCommand("""
            UPDATE analytics.events
            SET payload = payload || '{"unexpectedField": 42}'::jsonb
            WHERE source_task_id = @task AND event_type = 'task.plan.snapshot'
            """))
        {
            cmd.Parameters.AddWithValue("task", taskC.Task.Id);
            await cmd.ExecuteNonQueryAsync();
        }

        var verifyC = await store.VerifyAsync(scopeC, buildC.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.ContentMismatch, verifyC.VerificationStatus);
        Assert.Equal("source_payload_hash_mismatch", verifyC.InvalidationReason);
        Assert.False(verifyC.Checks.SourcePayloadHashValid);
    }

    [PostgreSqlFact]
    public async Task Corrupted_and_deleted_knowledge_checkpoints_fail_verification_with_explicit_statuses()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var t1 = await SeedTaskAsync(db, 0, 5);
        var t2 = await SeedTaskAsync(db, 0, -5);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var scope1 = new CreationDelayScope(1, TaskId: t1.Task.Id);
        var scope2 = new CreationDelayScope(1, TaskId: t2.Task.Id);
        var build1 = await store.BuildCreationDelayAsync(scope1, cutoff);
        var build2 = await store.BuildCreationDelayAsync(scope2, cutoff);

        // Corrupting knowledge_checkpoints digest invalidates the checkpoint check.
        await using (var corrupt = fixture.Connections.Target.CreateCommand("""
            UPDATE analytics.knowledge_checkpoints
            SET event_set_sha256 = repeat('0', 64)
            WHERE checkpoint_id = @cp
            """))
        {
            corrupt.Parameters.AddWithValue("cp", build1.KnowledgeCheckpointId!.Value);
            await corrupt.ExecuteNonQueryAsync();
        }

        var v1 = await store.VerifyAsync(scope1, build1.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, v1.VerificationStatus);
        Assert.Equal("checkpoint_invalid", v1.InvalidationReason);
        Assert.False(v1.Checks.CheckpointValid);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scope1, build1.DatasetBuildId));

        // Deleting knowledge_checkpoints row cascades and reports source_unavailable (checkpoint_missing).
        await using (var del = fixture.Connections.Target.CreateCommand("""
            DELETE FROM analytics.knowledge_checkpoints WHERE checkpoint_id = @cp
            """))
        {
            del.Parameters.AddWithValue("cp", build2.KnowledgeCheckpointId!.Value);
            await del.ExecuteNonQueryAsync();
        }

        var v2 = await store.VerifyAsync(scope2, build2.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.SourceUnavailable, v2.VerificationStatus);
        Assert.Equal("checkpoint_missing", v2.InvalidationReason);
        Assert.False(v2.Checks.CheckpointValid);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scope2, build2.DatasetBuildId));
    }

    [PostgreSqlFact]
    public async Task Owner_and_collaborative_consent_revoke_and_regrant_permanently_invalidate_prior_builds()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var personal = await SeedTaskAsync(db, 0, 10);
        var collaborative = await SeedTaskAsync(db, 120, 10, review: true);
        await GrantCollaborationAsync(db, collaborative.Task.Id);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var personalScope = new CreationDelayScope(1, TaskId: personal.Task.Id);
        var collabScope = new CreationDelayScope(1, TaskId: collaborative.Task.Id);

        var personalBuild = await store.BuildCreationDelayAsync(personalScope, cutoff);
        var collabBuild = await store.BuildCreationDelayAsync(collabScope, cutoff);
        Assert.True((await store.VerifyAsync(personalScope, personalBuild.DatasetBuildId)).IsVerified);
        Assert.True((await store.VerifyAsync(collabScope, collabBuild.DatasetBuildId)).IsVerified);

        // 1) Owner revoke invalidates BEFORE worker target purge and remains invalidated AFTER regrant.
        await SetOwnerConsentAsync(db, personal.Task.Id, false);
        Assert.True(await fixture.CountTaskEventsAsync(personal.Task.Id) > 0);
        var afterOwnerRevoke = await store.VerifyAsync(personalScope, personalBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, afterOwnerRevoke.VerificationStatus);
        Assert.Equal("consent_revoked", afterOwnerRevoke.InvalidationReason);
        Assert.Null(afterOwnerRevoke.DatasetContentHash);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(personalScope, personalBuild.DatasetBuildId));

        await SetOwnerConsentAsync(db, personal.Task.Id, true);
        var afterOwnerRegrant = await store.VerifyAsync(personalScope, personalBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, afterOwnerRegrant.VerificationStatus);
        Assert.Equal("consent_epoch_changed", afterOwnerRegrant.InvalidationReason);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(personalScope, personalBuild.DatasetBuildId));
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(personalScope, providedEnvelope: personalBuild));
        await fixture.DrainAsync();

        // 2) Collaborative revoke by contributor 2 invalidates BEFORE and AFTER regrant.
        var version = await db.TaskRequests.AsNoTracking().Where(t => t.Id == collaborative.Task.Id).Select(t => t.Version).SingleAsync();
        var revokedCollab = await TaskCollaborationTestServices.TaskRequests(db).UpdateCollaborativeMlConsentAsync(
            collaborative.Task.Id,
            new() { Version = version, Granted = false, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion },
            2);
        Assert.True(revokedCollab.Success, revokedCollab.Message);

        var afterCollabRevoke = await store.VerifyAsync(collabScope, collabBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, afterCollabRevoke.VerificationStatus);
        Assert.Equal("consent_revoked", afterCollabRevoke.InvalidationReason);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(collabScope, collabBuild.DatasetBuildId));

        version = await db.TaskRequests.AsNoTracking().Where(t => t.Id == collaborative.Task.Id).Select(t => t.Version).SingleAsync();
        var regrantedCollab = await TaskCollaborationTestServices.TaskRequests(db).UpdateCollaborativeMlConsentAsync(
            collaborative.Task.Id,
            new() { Version = version, Granted = true, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion },
            2);
        Assert.True(regrantedCollab.Success, regrantedCollab.Message);

        var afterCollabRegrant = await store.VerifyAsync(collabScope, collabBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, afterCollabRegrant.VerificationStatus);
        Assert.Equal("consent_epoch_changed", afterCollabRegrant.InvalidationReason);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(collabScope, collabBuild.DatasetBuildId));
    }

    [PostgreSqlFact]
    public async Task Workspace_member_loss_task_soft_delete_and_cross_tenant_scopes_block_metadata_and_content()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var workspaceA = new Workspace
        {
            Name = "Lineage Workspace A",
            Members =
            [
                new() { UserId = 1, Role = WorkspaceRole.Owner, JoinedAt = Cutoff().Date.AddDays(-5) },
                new() { UserId = 2, Role = WorkspaceRole.Member, JoinedAt = Cutoff().Date.AddDays(-5) },
                new() { UserId = 3, Role = WorkspaceRole.Member, JoinedAt = Cutoff().Date.AddDays(-5) }
            ]
        };
        var workspaceB = new Workspace
        {
            Name = "Lineage Workspace B",
            Members = [new() { UserId = 3, Role = WorkspaceRole.Owner, JoinedAt = Cutoff().Date.AddDays(-5) }]
        };
        db.Workspaces.AddRange(workspaceA, workspaceB);
        await db.SaveChangesAsync();

        var wsTask = await SeedTaskAsync(db, 180, -10, review: true, workspaceId: workspaceA.Id);
        await GrantCollaborationAsync(db, wsTask.Task.Id);
        var deletable = await SeedTaskAsync(db, 0, 5);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);

        var ownerWsScope = new CreationDelayScope(1, workspaceA.Id, wsTask.Task.Id);
        var viewerWsScope = new CreationDelayScope(3, workspaceA.Id, wsTask.Task.Id);
        var ownerBuild = await store.BuildCreationDelayAsync(ownerWsScope, cutoff);
        var viewerBuild = await store.BuildCreationDelayAsync(viewerWsScope, cutoff);

        // Cross-tenant / wrong-user / wrong-workspace verification must fail closed without leaking hashes or row counts.
        var crossUser = await store.VerifyAsync(new CreationDelayScope(2, workspaceA.Id, wsTask.Task.Id), ownerBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, crossUser.VerificationStatus);
        Assert.Equal("scope_access_denied", crossUser.InvalidationReason);
        Assert.Null(crossUser.DatasetContentHash);
        Assert.Null(crossUser.RowCount);

        var crossWorkspace = await store.VerifyAsync(new CreationDelayScope(3, workspaceB.Id, wsTask.Task.Id), viewerBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, crossWorkspace.VerificationStatus);
        Assert.Equal("scope_access_denied", crossWorkspace.InvalidationReason);
        Assert.Null(crossWorkspace.DatasetContentHash);

        // Removing viewer 3 from Workspace A invalidates viewerBuild immediately, and even re-adding does not restore epoch.
        var viewerMember = await db.WorkspaceMembers.AsNoTracking().SingleAsync(m => m.WorkspaceId == workspaceA.Id && m.UserId == 3);
        Assert.True((await TaskCollaborationTestServices.Workspaces(db, 1)
            .RemoveMemberAsync(workspaceA.Id, 3, new() { Version = viewerMember.Version })).Success);

        var viewerRemoved = await store.VerifyAsync(viewerWsScope, viewerBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, viewerRemoved.VerificationStatus);
        Assert.Equal("workspace_access_lost", viewerRemoved.InvalidationReason);
        Assert.Null(viewerRemoved.DatasetContentHash);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(viewerWsScope, viewerBuild.DatasetBuildId));

        // Removing contributor 2 from Workspace A invalidates ownerBuild even before target purge runs.
        var contributorMember = await db.WorkspaceMembers.AsNoTracking().SingleAsync(m => m.WorkspaceId == workspaceA.Id && m.UserId == 2);
        Assert.True((await TaskCollaborationTestServices.Workspaces(db, 1)
            .RemoveMemberAsync(workspaceA.Id, 2, new() { Version = contributorMember.Version })).Success);

        var contributorRemoved = await store.VerifyAsync(ownerWsScope, ownerBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, contributorRemoved.VerificationStatus);
        Assert.False(contributorRemoved.Checks.ConsentAndScopeValid);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(ownerWsScope, ownerBuild.DatasetBuildId));

        // Task soft-delete invalidates existing build before and after target purge.
        var delScope = new CreationDelayScope(1, TaskId: deletable.Task.Id);
        var delBuild = await store.BuildCreationDelayAsync(delScope, cutoff);
        Assert.True((await store.VerifyAsync(delScope, delBuild.DatasetBuildId)).IsVerified);

        await using var deletingDb = fixture.Source.CreateContext();
        var delRes = await TaskCollaborationTestServices.TaskRequests(deletingDb).DeleteTask(deletable.Task.Id, 1);
        Assert.True(delRes.Success, delRes.Message);

        var beforePurge = await store.VerifyAsync(delScope, delBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, beforePurge.VerificationStatus);
        Assert.Equal("task_deleted", beforePurge.InvalidationReason);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(delScope, delBuild.DatasetBuildId));

        await fixture.DrainAsync();
        var afterPurge = await store.VerifyAsync(delScope, delBuild.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, afterPurge.VerificationStatus);
        Assert.Equal("task_deleted", afterPurge.InvalidationReason);
    }

    [PostgreSqlFact]
    public async Task Source_event_deletion_and_provenance_retention_loss_report_source_unavailable_while_outbox_cleanup_stays_valid()
    {
        await using var fixture = await OpenAsync(new WorkerOptions { DeliveredRetentionDays = 1, CleanupBatchSize = 100 });
        await using var db = fixture.Source.CreateContext();
        var tEventLoss = await SeedTaskAsync(db, 0, 10);
        var tRetentionLoss = await SeedTaskAsync(db, 0, -10);
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var scopeEventLoss = new CreationDelayScope(1, TaskId: tEventLoss.Task.Id);
        var scopeRetentionLoss = new CreationDelayScope(1, TaskId: tRetentionLoss.Task.Id);

        var buildEventLoss = await store.BuildCreationDelayAsync(scopeEventLoss, cutoff);
        var buildRetentionLoss = await store.BuildCreationDelayAsync(scopeRetentionLoss, cutoff);

        // Normal worker outbox retention (aging out delivered non-control outbox payloads) keeps verification green!
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "AnalyticsOutboxMessages"
            SET "ProcessedAtUtc" = CURRENT_TIMESTAMP - interval '10 days'
            WHERE "ProcessingStatus" = 'delivered'
            """);
        var cleaned = await fixture.Outbox.CleanupAsync(default);
        Assert.True(cleaned > 0);
        Assert.True((await store.VerifyAsync(scopeEventLoss, buildEventLoss.DatasetBuildId)).IsVerified);
        Assert.True((await store.VerifyAsync(scopeRetentionLoss, buildRetentionLoss.DatasetBuildId)).IsVerified);

        // 1) Deleting an Analytics event row directly causes source_unavailable (source_events_missing).
        await using (var delEvent = fixture.Connections.Target.CreateCommand("""
            DELETE FROM analytics.events
            WHERE source_task_id = @task AND event_type = 'task.activity.TaskCompleted'
            """))
        {
            delEvent.Parameters.AddWithValue("task", tEventLoss.Task.Id);
            Assert.Equal(1, await delEvent.ExecuteNonQueryAsync());
        }

        var vEventLoss = await store.VerifyAsync(scopeEventLoss, buildEventLoss.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.SourceUnavailable, vEventLoss.VerificationStatus);
        Assert.Equal("source_events_missing", vEventLoss.InvalidationReason);
        Assert.False(vEventLoss.Checks.SourceEventMembershipValid);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scopeEventLoss, buildEventLoss.DatasetBuildId));

        // 2) Retention/archival loss of source domain provenance (TaskActivities / TaskPlanningSnapshots) causes source_unavailable.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "TaskPlanningSnapshots" WHERE "TaskRequestId" = {tRetentionLoss.Task.Id}
            """);

        var vRetentionLoss = await store.VerifyAsync(scopeRetentionLoss, buildRetentionLoss.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.SourceUnavailable, vRetentionLoss.VerificationStatus);
        Assert.Equal("source_provenance_unavailable", vRetentionLoss.InvalidationReason);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scopeRetentionLoss, buildRetentionLoss.DatasetBuildId));
    }

    [PostgreSqlFact]
    public async Task Version_mismatches_content_mismatches_and_tampered_metadata_return_exact_verification_statuses()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var item = await SeedTaskAsync(db, 60, 15);
        await fixture.DrainAsync();

        var scope = new CreationDelayScope(1, TaskId: item.Task.Id);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var valid = await store.BuildCreationDelayAsync(scope, Cutoff());

        DatasetLineageEnvelope Resign(DatasetLineageManifest m) => new(
            m.DatasetBuildId, m.DatasetContractVersion, m.LineageSchemaVersion,
            m.KnowledgeCheckpointId, m.DatasetContentHash, m.RowCount,
            DatasetVerificationStatus.Verified, null, m,
            DatasetCanonicalHash.SignManifest(Key, m));

        // Wrong lineage schema version -> version_unsupported.
        var badLineageSchema = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { LineageSchemaVersion = 99 }));
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badLineageSchema.VerificationStatus);
        Assert.Equal("unsupported_lineage_schema_version", badLineageSchema.InvalidationReason);
        Assert.False(badLineageSchema.Checks.ManifestVersionsValid);

        // Wrong dataset contract version -> version_unsupported.
        var badDatasetContract = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { DatasetContractVersion = "creation_delay_v9" }));
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badDatasetContract.VerificationStatus);
        Assert.Equal("unsupported_dataset_contract_version", badDatasetContract.InvalidationReason);

        // Wrong event / projection / label schema versions -> version_unsupported.
        var badEventSchema = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { EventSchemaVersion = 2 }));
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badEventSchema.VerificationStatus);
        Assert.Equal("unsupported_event_schema_version", badEventSchema.InvalidationReason);

        var badProjectionSchema = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { ProjectionSchemaVersion = 2 }));
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badProjectionSchema.VerificationStatus);
        Assert.Equal("unsupported_projection_schema_version", badProjectionSchema.InvalidationReason);

        var badLabelSchema = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { LabelSchemaVersion = 2 }));
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badLabelSchema.VerificationStatus);
        Assert.Equal("unsupported_label_schema_version", badLabelSchema.InvalidationReason);

        // Wrong feature version -> version_unsupported.
        var badFeatureVersion = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { FeatureSchemaVersion = 2 }));
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badFeatureVersion.VerificationStatus);
        Assert.Equal("unsupported_feature_schema_version", badFeatureVersion.InvalidationReason);
        Assert.False(badFeatureVersion.Checks.BuilderAndFeatureVersionsValid);

        // Wrong builder version (both via different Git SHA store and modified BuilderVersion) -> version_unsupported.
        var otherBuilderStore = new DatasetLineageStore(fixture.Connections, Key, OtherGitSha);
        var badBuilder = await otherBuilderStore.VerifyAsync(scope, valid.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.VersionUnsupported, badBuilder.VerificationStatus);
        Assert.Equal("unsupported_builder_version", badBuilder.InvalidationReason);
        Assert.False(badBuilder.Checks.BuilderAndFeatureVersionsValid);

        // Row-count mismatch -> content_mismatch.
        var rowMismatch = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { RowCount = 2 }));
        Assert.Equal(DatasetVerificationStatus.ContentMismatch, rowMismatch.VerificationStatus);
        Assert.Equal("row_count_mismatch", rowMismatch.InvalidationReason);
        Assert.False(rowMismatch.Checks.RowCountValid);

        // Content-hash mismatch -> content_mismatch.
        var hashMismatch = await store.VerifyAsync(scope, providedEnvelope: Resign(valid.Manifest with { DatasetContentHash = new string('f', 64) }));
        Assert.Equal(DatasetVerificationStatus.ContentMismatch, hashMismatch.VerificationStatus);
        Assert.Equal("dataset_content_hash_mismatch", hashMismatch.InvalidationReason);
        Assert.False(hashMismatch.Checks.DatasetContentHashValid);

        var differentManifest = await store.VerifyAsync(scope,
            providedEnvelope: Resign(valid.Manifest with { CreatedAtUtc = valid.Manifest.CreatedAtUtc.AddSeconds(1) }));
        Assert.False(differentManifest.IsVerified);
        Assert.Equal("manifest_tampered", differentManifest.InvalidationReason);

        // Unsigned metadata tampering on provided envelope -> invalidated (manifest_tampered).
        var unsignedTampered = valid with { Manifest = valid.Manifest with { CreatedAtUtc = valid.Manifest.CreatedAtUtc.AddSeconds(5) } };
        var tamperedEnvResult = await store.VerifyAsync(scope, providedEnvelope: unsignedTampered);
        Assert.Equal(DatasetVerificationStatus.Invalidated, tamperedEnvResult.VerificationStatus);
        Assert.Equal("manifest_tampered", tamperedEnvResult.InvalidationReason);

        await using (var row = fixture.Connections.Target.CreateCommand("""
            UPDATE analytics.dataset_lineage_rows SET source_task_id = source_task_id + 1 WHERE dataset_build_id = @id
            """))
        {
            row.Parameters.AddWithValue("id", valid.DatasetBuildId);
            await row.ExecuteNonQueryAsync();
        }
        var wrongRowScope = await store.VerifyAsync(scope, valid.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.ContentMismatch, wrongRowScope.VerificationStatus);
        Assert.Equal("row_provenance_mismatch", wrongRowScope.InvalidationReason);

        // Direct SQL metadata tampering on analytics.dataset_lineage_builds -> invalidated (manifest_tampered).
        await using (var tamperDb = fixture.Connections.Target.CreateCommand("""
            UPDATE analytics.dataset_lineage_builds SET row_count = 42 WHERE dataset_build_id = @id
            """))
        {
            tamperDb.Parameters.AddWithValue("id", valid.DatasetBuildId);
            await tamperDb.ExecuteNonQueryAsync();
        }
        var tamperedDbResult = await store.VerifyAsync(scope, valid.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.Invalidated, tamperedDbResult.VerificationStatus);
        Assert.Equal("manifest_tampered", tamperedDbResult.InvalidationReason);
        await Assert.ThrowsAsync<DatasetLineageException>(() => store.ReadCreationDelayAsync(scope, valid.DatasetBuildId));
    }

    [PostgreSqlFact]
    public async Task Empty_single_multi_row_datasets_creation_delay_regressions_and_repeated_verify_are_deterministic()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);

        // 1) Completely empty scope (0 tasks).
        var emptyZero = await store.BuildCreationDelayAsync(new(1), Cutoff());
        Assert.Equal(0, emptyZero.RowCount);
        Assert.Equal(0, emptyZero.Manifest.SourceEventCount);
        Assert.Null(emptyZero.KnowledgeCheckpointId);
        Assert.Empty((await store.ReadCreationDelayAsync(new(1), emptyZero.DatasetBuildId)).Rows);
        Assert.True((await store.VerifyAsync(new(1), emptyZero.DatasetBuildId)).IsVerified);

        // 2) Seed full spectrum of Creation Delay regression cases:
        //    - Positive/negative UTC offsets (-330, 0, +180, +840)
        //    - Later deadline revisions (must preserve original_due_at_utc label!)
        //    - Direct completion vs review-approved completion
        //    - Missing snapshot, missing deadline, unfinished, cancelled, reopened <= cutoff, reopened > cutoff
        var earlyNeg = await SeedTaskAsync(db, -330, -1);
        var exactZero = await SeedTaskAsync(db, 0, 0);
        var latePos = await SeedTaskAsync(db, 840, 1);
        var reviewApproved = await SeedTaskAsync(db, 180, 10, review: true);
        await GrantCollaborationAsync(db, reviewApproved.Task.Id);

        // Later deadline revisions must not alter CreationDelayRow OriginalDueAtUtc or IsLate!
        earlyNeg.Task.DueDate = earlyNeg.InitialDate.AddDays(-5);
        latePos.Task.DueDate = latePos.InitialDate.AddDays(10);
        db.TaskPlanningRevisions.AddRange(MakeRevision(earlyNeg), MakeRevision(latePos));

        var noSnapshot = await SeedTaskAsync(db, 0, null, snapshot: false);
        var noDeadline = await SeedTaskAsync(db, 0, null, deadline: false);
        var unfinished = await SeedTaskAsync(db, 0, null);
        var cancelled = await SeedTaskAsync(db, 0, null);
        cancelled.Task.Status = TaskStatus.Cancelled;
        db.TaskActivities.Add(MakeActivity(cancelled.Task, cancelled.CreatedAt.AddHours(1),
            TaskActivityType.TaskCancelled, TaskStatus.Pending, TaskStatus.Cancelled));

        var reopened = await SeedTaskAsync(db, 0, -20);
        reopened.Task.Status = TaskStatus.Pending;
        var reopenAt = reopened.DueAt!.Value.AddSeconds(30);
        db.TaskActivities.Add(MakeActivity(reopened.Task, reopenAt,
            TaskActivityType.TaskReopened, TaskStatus.Completed, TaskStatus.Pending));

        await db.SaveChangesAsync();
        await fixture.DrainAsync();

        // Single-task empty dataset (1 unfinished task: 0 rows, 1 checkpoint!).
        var unfinishedScope = new CreationDelayScope(1, TaskId: unfinished.Task.Id);
        var emptyWithCheckpoint = await store.BuildCreationDelayAsync(unfinishedScope, Cutoff());
        Assert.Equal(0, emptyWithCheckpoint.RowCount);
        Assert.NotNull(emptyWithCheckpoint.KnowledgeCheckpointId);
        Assert.Equal(1, emptyWithCheckpoint.Manifest.EligibilitySummary.ExclusionCounts["unfinished"]);
        Assert.Empty((await store.ReadCreationDelayAsync(unfinishedScope, emptyWithCheckpoint.DatasetBuildId)).Rows);

        // Reopen censoring: before reopenAt, task is eligible; at Cutoff() (after reopenAt), excluded as reopened_unfinished.
        var reopenedScope = new CreationDelayScope(1, TaskId: reopened.Task.Id);
        var beforeReopenBuild = await store.BuildCreationDelayAsync(reopenedScope, reopenAt.AddSeconds(-1));
        Assert.Equal(1, beforeReopenBuild.RowCount);
        var beforeReopenRow = Assert.Single((await store.ReadCreationDelayAsync(reopenedScope, beforeReopenBuild.DatasetBuildId)).Rows);
        Assert.False(beforeReopenRow.IsLate);

        // Full multi-row cohort parity with legacy CreationDelayDataset!
        var fullCutoff = Cutoff();
        var fullScope = new CreationDelayScope(1);
        var lineageBuild = await store.BuildCreationDelayAsync(fullScope, fullCutoff);
        var legacyDataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var legacyRef = await legacyDataset.BuildAsync(fullScope, fullCutoff);
        var legacyRows = await legacyDataset.ReadAsync(legacyRef, fullScope);
        var lineageRead = await store.ReadCreationDelayAsync(fullScope, lineageBuild.DatasetBuildId);

        Assert.Equal(4, lineageRead.RowCount);
        Assert.Equal(
            legacyRows.OrderBy(r => r.TaskKey, StringComparer.Ordinal).ToArray(),
            lineageRead.Rows.ToArray());

        Assert.Equal(legacyRef.Manifest.Exclusions, lineageBuild.Manifest.EligibilitySummary.ExclusionCounts);
        Assert.Equal(1, lineageBuild.Manifest.QualitySummary.MissingEvidenceCounts["missing_initial_snapshot"]);
        Assert.Equal(1, lineageBuild.Manifest.QualitySummary.MissingEvidenceCounts["missing_initial_deadline"]);
        Assert.Equal(3, lineageBuild.Manifest.EligibilitySummary.OutcomeCounts["completed_direct"]);
        Assert.Equal(1, lineageBuild.Manifest.EligibilitySummary.OutcomeCounts["completed_review_approved"]);

        // Repeated verify calls produce byte-for-byte identical JSON without side effects.
        var verify1 = JsonSerializer.Serialize(await store.VerifyAsync(fullScope, lineageBuild.DatasetBuildId));
        var verify2 = JsonSerializer.Serialize(await store.VerifyAsync(fullScope, lineageBuild.DatasetBuildId));
        var verify3 = JsonSerializer.Serialize(await store.VerifyAsync(fullScope, providedEnvelope: lineageBuild));
        Assert.Equal(verify1, verify2);
        Assert.Equal(verify1, verify3);
    }

    [PostgreSqlFact]
    public async Task Cli_commands_explain_lineage_fields_return_machine_readable_json_and_hide_private_data()
    {
        await using var fixture = await OpenAsync();
        await using var db = fixture.Source.CreateContext();
        var seeded = await SeedTaskAsync(db, -330, 15);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content")
            VALUES ({seeded.Task.Id}, 1, 'ConfidentialSecretMessageText')
            """);
        await fixture.DrainAsync();

        var cutoffIso = Cutoff().ToString("O");
        var (buildExit, buildStdout, buildStderr) = await RunCliAsync(
            fixture, null, "dataset-lineage", "build", "creation_delay_v1", "1", "-", seeded.Task.Id.ToString(), cutoffIso);
        Assert.Equal(0, buildExit);
        Assert.True(string.IsNullOrWhiteSpace(buildStderr), buildStderr);
        Assert.DoesNotContain("ConfidentialSecretMessageText", buildStdout);
        Assert.DoesNotContain("requester_user_id", buildStdout);
        Assert.DoesNotContain("source_task_id", buildStdout);

        using var buildDoc = JsonDocument.Parse(buildStdout);
        var buildId = buildDoc.RootElement.GetProperty("dataset_build_id").GetGuid().ToString("D");
        Assert.Equal("creation_delay_v1", buildDoc.RootElement.GetProperty("dataset_contract_version").GetString());
        Assert.Equal("verified", buildDoc.RootElement.GetProperty("verification_status").GetString());
        Assert.Equal(1, buildDoc.RootElement.GetProperty("row_count").GetInt32());
        Assert.NotEqual(Guid.Empty, buildDoc.RootElement.GetProperty("knowledge_checkpoint_id").GetGuid());

        // Verify by build ID and via stdin.
        var (verifyExit, verifyStdout, _) = await RunCliAsync(
            fixture, null, "dataset-lineage", "verify", "1", "-", seeded.Task.Id.ToString(), buildId);
        Assert.Equal(0, verifyExit);
        var (verifyStdinExit, verifyStdinStdout, _) = await RunCliAsync(
            fixture, buildStdout, "dataset-lineage", "verify", "1", "-", seeded.Task.Id.ToString(), "-");
        Assert.Equal(0, verifyStdinExit);
        Assert.Equal(verifyStdout, verifyStdinStdout);

        // Read by build ID.
        var (readExit, readStdout, _) = await RunCliAsync(
            fixture, null, "dataset-lineage", "read", "1", "-", seeded.Task.Id.ToString(), buildId);
        Assert.Equal(0, readExit);
        using (var readDoc = JsonDocument.Parse(readStdout))
        {
            var row = Assert.Single(readDoc.RootElement.GetProperty("rows").EnumerateArray());
            Assert.True(row.GetProperty("is_late").GetBoolean());
        }

        // Revoke consent -> verify returns exit 1 with machine-readable invalidated status; read returns exit 1 with empty stdout!
        await SetOwnerConsentAsync(db, seeded.Task.Id, false);
        var (invVerifyExit, invVerifyStdout, _) = await RunCliAsync(
            fixture, null, "dataset-lineage", "verify", "1", "-", seeded.Task.Id.ToString(), buildId);
        Assert.Equal(1, invVerifyExit);
        using (var invDoc = JsonDocument.Parse(invVerifyStdout))
        {
            Assert.Equal("invalidated", invDoc.RootElement.GetProperty("verification_status").GetString());
            Assert.Equal("consent_revoked", invDoc.RootElement.GetProperty("invalidation_reason").GetString());
        }

        var (invReadExit, invReadStdout, invReadStderr) = await RunCliAsync(
            fixture, null, "dataset-lineage", "read", "1", "-", seeded.Task.Id.ToString(), buildId);
        Assert.Equal(1, invReadExit);
        Assert.Equal(string.Empty, invReadStdout);
        using (var errDoc = JsonDocument.Parse(invReadStderr))
        {
            Assert.Equal("invalidated", errDoc.RootElement.GetProperty("verification_status").GetString());
            Assert.Equal("consent_revoked", errDoc.RootElement.GetProperty("invalidation_reason").GetString());
        }
    }

    [PostgreSqlFact]
    public async Task Thousand_plus_event_multirow_benchmark_and_migration_rollback_preserve_analytics_and_checkpoints()
    {
        await using var fixture = await OpenAsync(new WorkerOptions { BatchSize = 1000, Concurrency = 4, PollMilliseconds = 100 });
        await using var db = fixture.Source.CreateContext();

        const int taskCount = 20;
        const int messagesPerTask = 55; // 20 * (55 + 3 lifecycle/snapshot) > 1,100 Analytics events
        for (var i = 0; i < taskCount; i++)
        {
            var item = await SeedTaskAsync(db, offsetMinutes: (i % 5 - 2) * 60, completionDeltaSeconds: i % 2 == 0 ? -15 : 15);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content")
                SELECT {item.Task.Id}, 1, 'benchmark fixture message' FROM generate_series(1, {messagesPerTask})
                """);
        }

        using (var telemetry = new WorkerTelemetry())
        using (var worker = fixture.Worker(telemetry))
        {
            await worker.StartAsync(default);
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (await fixture.CountAsync("events") < taskCount * (messagesPerTask + 4))
                    await Task.Delay(100, deadline.Token);
            }
            finally { await worker.StopAsync(default); }
        }
        await fixture.DrainAsync();

        var cutoff = Cutoff();
        var scope = new CreationDelayScope(1);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);

        var sourceDbName = new NpgsqlConnectionStringBuilder(fixture.Source.ConnectionString).Database;
        var targetDbName = new NpgsqlConnectionStringBuilder(fixture.Target.ConnectionString).Database;

        var benchmarkScope = new AsyncLocal<bool>();
        var phaseDurations = new System.Collections.Concurrent.ConcurrentDictionary<string, double>(StringComparer.Ordinal);
        var sourceQueries = 0;
        var targetQueries = 0;

        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is "TaskTracker.Analytics.DatasetLineage" or "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (!benchmarkScope.Value) return;
                if (activity.Source.Name == "TaskTracker.Analytics.DatasetLineage")
                {
                    phaseDurations[activity.OperationName] = activity.Duration.TotalMilliseconds;
                }
                else if (activity.Source.Name == "Npgsql")
                {
                    var dbTag = (activity.GetTagItem("db.namespace") ?? activity.GetTagItem("db.name"))?.ToString();
                    if (dbTag == sourceDbName) Interlocked.Increment(ref sourceQueries);
                    else if (dbTag == targetDbName) Interlocked.Increment(ref targetQueries);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        benchmarkScope.Value = true;

        var sw = Stopwatch.StartNew();
        var built = await store.BuildCreationDelayAsync(scope, cutoff);
        var buildWallMs = sw.Elapsed.TotalMilliseconds;
        var buildHashMs = phaseDurations.GetValueOrDefault("canonical_hashing");
        var buildSourceQueries = Interlocked.Exchange(ref sourceQueries, 0);
        var buildTargetQueries = Interlocked.Exchange(ref targetQueries, 0);

        Assert.Equal(taskCount, built.RowCount);
        Assert.True(built.Manifest.SourceEventCount >= 1160);

        phaseDurations.Clear();
        sw.Restart();
        var verified = await store.VerifyAsync(scope, built.DatasetBuildId);
        var verifyWallMs = sw.Elapsed.TotalMilliseconds;
        var verifyHashMs = phaseDurations.GetValueOrDefault("canonical_hashing");
        var verifySourceQueries = Interlocked.Exchange(ref sourceQueries, 0);
        var verifyTargetQueries = Interlocked.Exchange(ref targetQueries, 0);
        Assert.True(verified.IsVerified);

        var manifestJsonBytes = DatasetCanonicalHash.SerializeCanonical(built).Length;
        long persistedPayloadBytes;
        long totalRelationBytes;
        await using (var sizeCmd = fixture.Connections.Target.CreateCommand("""
            SELECT
                (SELECT COALESCE(sum(pg_column_size(b)), 0) FROM analytics.dataset_lineage_builds b) +
                (SELECT COALESCE(sum(pg_column_size(c)), 0) FROM analytics.dataset_lineage_checkpoints c) +
                (SELECT COALESCE(sum(pg_column_size(r)), 0) FROM analytics.dataset_lineage_rows r),
                pg_total_relation_size('analytics.dataset_lineage_builds') +
                pg_total_relation_size('analytics.dataset_lineage_checkpoints') +
                pg_total_relation_size('analytics.dataset_lineage_rows')
            """))
        {
            await using var reader = await sizeCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            persistedPayloadBytes = reader.GetInt64(0);
            totalRelationBytes = reader.GetInt64(1);
        }

        output.WriteLine(
            $"BENCHMARK Tasks={taskCount} SourceEvents={built.Manifest.SourceEventCount} Rows={built.RowCount} | " +
            $"BuildMs={buildWallMs:F2} BuildHashMs={buildHashMs:F3} BuildQueries(Source={buildSourceQueries},Target={buildTargetQueries}) | " +
            $"VerifyMs={verifyWallMs:F2} VerifyHashMs={verifyHashMs:F3} VerifyQueries(Source={verifySourceQueries},Target={verifyTargetQueries}) | " +
            $"ManifestJsonBytes={manifestJsonBytes} TupleBytes={persistedPayloadBytes} TotalRelationBytes={totalRelationBytes}");

        // Migration 003 rollback must preserve all analytics.events and 002 knowledge_checkpoints!
        var eventsBeforeRollback = await fixture.CountAsync("events");
        var checkpointsBeforeRollback = await fixture.CountAsync("knowledge_checkpoints");
        var checkpointMembersBeforeRollback = await fixture.CountAsync("knowledge_checkpoint_events");

        await fixture.ExecuteTargetAsync(await MigrationAsync("003_dataset_lineage.down.sql"));

        Assert.Equal(eventsBeforeRollback, await fixture.CountAsync("events"));
        Assert.Equal(checkpointsBeforeRollback, await fixture.CountAsync("knowledge_checkpoints"));
        Assert.Equal(checkpointMembersBeforeRollback, await fixture.CountAsync("knowledge_checkpoint_events"));

        // Verify fails closed with source_unavailable when 003 tables are rolled back.
        var duringRollback = await store.VerifyAsync(scope, built.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.SourceUnavailable, duringRollback.VerificationStatus);
        Assert.Equal("lineage_schema_unavailable", duringRollback.InvalidationReason);

        // Reapplying 003 restores build capability cleanly and reproduces the exact same dataset_content_hash!
        await fixture.ExecuteTargetAsync(await MigrationAsync("003_dataset_lineage.sql"));
        var oldBuildAfterReapply = await store.VerifyAsync(scope, built.DatasetBuildId);
        Assert.Equal(DatasetVerificationStatus.SourceUnavailable, oldBuildAfterReapply.VerificationStatus);
        Assert.Equal("build_not_found", oldBuildAfterReapply.InvalidationReason);

        var rebuilt = await store.BuildCreationDelayAsync(scope, cutoff);
        Assert.Equal(built.DatasetContentHash, rebuilt.DatasetContentHash);
        Assert.True((await store.VerifyAsync(scope, rebuilt.DatasetBuildId)).IsVerified);
    }

    [PostgreSqlFact]
    public async Task Revoked_task_verify_and_read_fail_without_dataset_evidence_even_when_builder_is_unsupported()
    {
        await using var fixture = await OpenAsync();
        await using var source = fixture.Source.CreateContext();
        var task = await SeedTaskAsync(source, 0, 10);
        await fixture.DrainAsync();
        var scope = new CreationDelayScope(1, TaskId: task.Task.Id);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var cutoff = Cutoff();
        var build = await store.BuildCreationDelayAsync(scope, cutoff);
        var concurrentVerify = store.VerifyAsync(scope, build.DatasetBuildId);
        var concurrentRead = store.ReadCreationDelayAsync(scope, build.DatasetBuildId);
        var concurrentBuild = store.BuildCreationDelayAsync(scope, cutoff);
        await Task.WhenAll(concurrentVerify, concurrentRead, concurrentBuild);
        Assert.True((await concurrentVerify).IsVerified);
        Assert.Equal(build.DatasetContentHash, (await concurrentRead).DatasetContentHash);
        Assert.Equal(build.DatasetContentHash, (await concurrentBuild).DatasetContentHash);
        await SetOwnerConsentAsync(source, task.Task.Id, false);
        var otherBuilder = new DatasetLineageStore(fixture.Connections, Key, OtherGitSha);
        var verify = await otherBuilder.VerifyAsync(scope, build.DatasetBuildId);
        Assert.False(verify.IsVerified);
        Assert.Null(verify.DatasetContentHash);
        Assert.Null(verify.KnowledgeCheckpointId);
        Assert.Null(verify.RowCount);
        var denied = await Assert.ThrowsAsync<DatasetLineageException>(() => otherBuilder.ReadCreationDelayAsync(scope, build.DatasetBuildId));
        Assert.Null(denied.Verification.KnowledgeCheckpointId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.BuildCreationDelayAsync(scope, Cutoff()));
    }

    [PostgreSqlFact]
    public async Task Build_and_verify_wait_for_source_consent_writer_and_fail_closed_after_commit()
    {
        await using var fixture = await OpenAsync();
        await using var source = fixture.Source.CreateContext();
        var task = await SeedTaskAsync(source, 0, 10);
        await fixture.DrainAsync();
        var scope = new CreationDelayScope(1, TaskId: task.Task.Id);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        var initial = await store.BuildCreationDelayAsync(scope, Cutoff());
        var initialCount = await fixture.CountAsync("knowledge_checkpoints");

        await using var writer = fixture.Source.CreateContext();
        await using var tx = await writer.Database.BeginTransactionAsync();
        await writer.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "TaskRequests" SET "MlConsentGranted" = false, "MlConsentRevokedAt" = clock_timestamp()
            WHERE "Id" = {task.Task.Id}
            """);
        var build = store.BuildCreationDelayAsync(scope, Cutoff());
        var verify = store.VerifyAsync(scope, initial.DatasetBuildId);
        await using var observer = fixture.Source.CreateContext();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!await observer.Database.SqlQueryRaw<bool>("""
            SELECT count(*) >= 2 AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND pid <> pg_backend_pid()
              AND wait_event_type = 'Lock' AND query LIKE '%FOR NO KEY UPDATE%'
            """).SingleAsync(deadline.Token))
        {
            Assert.False(build.IsCompleted);
            Assert.False(verify.IsCompleted);
            await Task.Delay(25, deadline.Token);
        }
        await tx.CommitAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => build);
        Assert.Equal("consent_revoked", (await verify).InvalidationReason);
        Assert.Equal(1L, await fixture.CountAsync("dataset_lineage_builds"));
        Assert.Equal(initialCount, await fixture.CountAsync("knowledge_checkpoints"));
    }

    [PostgreSqlFact]
    public async Task Older_purge_delivery_does_not_invalidate_new_consent_epoch()
    {
        await using var fixture = await OpenAsync();
        await using var source = fixture.Source.CreateContext();
        var task = await SeedTaskAsync(source, 0, 10);
        var scope = new CreationDelayScope(1, TaskId: task.Task.Id);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        await SetOwnerConsentAsync(source, task.Task.Id, false);
        await SetOwnerConsentAsync(source, task.Task.Id, true);
        await source.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content")
            VALUES ({task.Task.Id}, 1, 'new consent period')
            """);
        var items = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 100, default);
        var oldPurge = Assert.Single(items, e => e.EventType == ClaimedEvent.OwnerRevoked);
        var current = Assert.Single(items, e => e.EventType == "task.discussion.message_created");
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(current, default));
        var build = await store.BuildCreationDelayAsync(scope, Cutoff());
        Assert.Equal(1, build.Manifest.SourceEventCount);
        Assert.True((await store.VerifyAsync(scope, build.DatasetBuildId)).IsVerified);
        Assert.Equal(DeliveryOutcome.Revoked, await fixture.Delivery.ProcessAsync(oldPurge, default));
        Assert.True((await store.VerifyAsync(scope, build.DatasetBuildId)).IsVerified);
        Assert.Equal(build.DatasetContentHash, (await store.ReadCreationDelayAsync(scope, build.DatasetBuildId)).DatasetContentHash);
    }

    [PostgreSqlFact]
    public async Task Lineage_commit_failure_rolls_back_build_and_its_new_checkpoints()
    {
        await using var fixture = await OpenAsync();
        await using var source = fixture.Source.CreateContext();
        var task = await SeedTaskAsync(source, 0, 10);
        await fixture.DrainAsync();
        await fixture.ExecuteTargetAsync("""
            CREATE FUNCTION analytics.reject_test_lineage_commit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'test commit failure'; END $$;
            CREATE CONSTRAINT TRIGGER reject_test_lineage_commit AFTER INSERT ON analytics.dataset_lineage_builds
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION analytics.reject_test_lineage_commit();
            """);
        var scope = new CreationDelayScope(1, TaskId: task.Task.Id);
        var store = new DatasetLineageStore(fixture.Connections, Key, GitSha);
        await Assert.ThrowsAsync<PostgresException>(() => store.BuildCreationDelayAsync(scope, Cutoff()));
        Assert.Equal(0L, await fixture.CountAsync("dataset_lineage_builds"));
        Assert.Equal(0L, await fixture.CountAsync("dataset_lineage_rows"));
        Assert.Equal(0L, await fixture.CountAsync("knowledge_checkpoints"));
        Assert.Equal(0L, await fixture.CountAsync("event_availability"));
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(
        Fixture fixture,
        string? stdin,
        params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(DatasetLineageStore).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["ConnectionStrings__AnalyticsSource"] = fixture.Source.ConnectionString;
        start.Environment["ConnectionStrings__AnalyticsTarget"] = fixture.Target.ConnectionString;
        start.Environment["TASKTRACKER_DATASET_KEY"] = Convert.ToBase64String(Key);
        start.Environment["TASKTRACKER_DATASET_GIT_SHA"] = GitSha;

        using var process = Process.Start(start)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            if (stdin is not null)
                await process.StandardInput.WriteAsync(stdin.AsMemory(), deadline.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static async Task<Fixture> OpenAsync(WorkerOptions? options = null)
    {
        var fixture = await Fixture.CreateAsync(options);
        await fixture.ExecuteTargetAsync(await MigrationAsync("002_knowledge_checkpoints.sql"));
        await fixture.ExecuteTargetAsync(await MigrationAsync("003_dataset_lineage.sql"));
        return fixture;
    }

    private static async Task<string> MigrationAsync(string name)
    {
        var assembly = typeof(DatasetLineageStore).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(
            Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("." + name, StringComparison.Ordinal)))!);
        return await reader.ReadToEndAsync();
    }

    private static async Task SetOwnerConsentAsync(TaskTrackerDbContext db, int taskId, bool granted)
    {
        var version = await db.TaskRequests.AsNoTracking().Where(t => t.Id == taskId).Select(t => t.Version).SingleAsync();
        var response = await TaskCollaborationTestServices.TaskRequests(db).UpdateMlConsentAsync(
            taskId, new() { Version = version, Granted = granted, PolicyVersion = granted ? TaskMlConsentEvent.CurrentPolicyVersion : null }, 1);
        Assert.True(response.Success, response.Message);
    }

    private static async Task GrantCollaborationAsync(TaskTrackerDbContext db, int taskId)
    {
        var manager = TaskCollaborationTestServices.TaskRequests(db);
        foreach (var actor in new[] { 1, 2 })
        {
            var version = await db.TaskRequests.AsNoTracking().Where(x => x.Id == taskId).Select(x => x.Version).SingleAsync();
            var result = await manager.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = version, Granted = true, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion }, actor);
            Assert.True(result.Success, result.Message);
        }
    }

    private sealed record SeededTask(TaskRequest Task, DateTime CreatedAt, DateOnly InitialDate, DateTime? DueAt);

    private static async Task<SeededTask> SeedTaskAsync(
        TaskTrackerDbContext db,
        int offsetMinutes,
        int? completionDeltaSeconds,
        bool snapshot = true,
        bool deadline = true,
        bool review = false,
        int? workspaceId = null,
        TaskPriority priority = TaskPriority.Medium)
    {
        var created = Cutoff().Date.AddDays(-3).AddHours(9);
        var localDate = DateOnly.FromDateTime(created.AddMinutes(offsetMinutes));
        var dueDate = localDate.AddDays(1);
        var due = deadline ? TaskPlanningSnapshot.ComputeOriginalDueAtUtc(dueDate, offsetMinutes) : (DateTime?)null;

        var task = TestDatabase.Task();
        task.Id = 0;
        task.Priority = priority;
        task.WorkspaceId = workspaceId;
        task.CreatedAt = created;
        task.DueDate = deadline ? dueDate : null;
        task.MlConsentGranted = true;
        task.MlConsentGrantedAt = created;
        task.MlConsentPolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion;
        if (review) task.AssigneeUserId = 2;

        db.TaskRequests.Add(task);
        db.TaskMlConsentEvents.Add(new()
        {
            TaskRequest = task,
            ActorUserId = 1,
            Granted = true,
            OccurredAtUtc = created,
            PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion
        });
        db.TaskActivities.Add(MakeActivity(task, created, TaskActivityType.TaskCreated, null, null));

        if (snapshot)
        {
            db.TaskPlanningSnapshots.Add(new()
            {
                TaskRequest = task,
                CreatedAtUtc = created,
                InitialUtcOffsetMinutes = offsetMinutes,
                InitialPriority = task.Priority,
                InitialDueDate = task.DueDate,
                OriginalDueAtUtc = due,
                InitialPlannedCalendarDays = deadline ? 1 : null,
                InitialPlannedDurationSeconds = due.HasValue ? (long)Math.Round((due.Value - created).TotalSeconds) : null,
                InitialAssignmentState = review ? TaskInitialAssignmentState.Delegated : TaskInitialAssignmentState.Unassigned,
                InitialVisibility = task.Visibility,
                IsWorkspaceTask = workspaceId.HasValue,
                InitialTitleLength = task.Title.Length,
                InitialDescriptionLength = task.Description.Length
            });
        }

        if (review)
        {
            if (!workspaceId.HasValue)
            {
                db.TaskShares.Add(new()
                {
                    TaskRequest = task,
                    SharedWithUserId = 2,
                    SharedAt = created,
                    Permission = TaskPermission.Edit
                });
            }
            db.TaskActivities.Add(new()
            {
                TaskRequest = task,
                ActorUserId = 1,
                TargetUserId = 2,
                CreatedAt = created,
                ActivityType = TaskActivityType.UserAssigned
            });
        }

        await db.SaveChangesAsync();

        if (completionDeltaSeconds.HasValue)
        {
            task.Status = TaskStatus.Completed;
            var completed = due!.Value.AddSeconds(completionDeltaSeconds.Value);
            if (review)
            {
                var submission = new TaskSubmission
                {
                    TaskRequest = task,
                    SubmittedByUserId = 2,
                    RevisionNumber = 1,
                    CreatedAt = created.AddMinutes(5),
                    Content = "fixture"
                };
                var decision = new TaskSubmissionReview
                {
                    TaskSubmission = submission,
                    ReviewerUserId = 1,
                    Decision = TaskReviewDecision.Approved,
                    CreatedAt = completed
                };
                db.TaskActivities.Add(MakeActivity(task, created.AddMinutes(1), TaskActivityType.WorkStarted,
                    TaskStatus.Pending, TaskStatus.InProgress, 2));
                db.TaskActivities.Add(MakeActivity(task, submission.CreatedAt, TaskActivityType.SubmissionCreated,
                    TaskStatus.InProgress, TaskStatus.InReview, 2, submission));
                db.TaskActivities.Add(MakeActivity(task, completed, TaskActivityType.SubmissionApproved,
                    TaskStatus.InReview, TaskStatus.Completed, 1, submission, decision));
            }
            else
            {
                db.TaskActivities.Add(MakeActivity(task, completed, TaskActivityType.TaskCompleted,
                    TaskStatus.Pending, TaskStatus.Completed));
            }
            await db.SaveChangesAsync();
        }

        return new(task, created, dueDate, due);
    }

    private static TaskActivity MakeActivity(
        TaskRequest task,
        DateTime time,
        TaskActivityType type,
        TaskStatus? from,
        TaskStatus? to,
        int actor = 1,
        TaskSubmission? submission = null,
        TaskSubmissionReview? review = null) => new()
    {
        TaskRequest = task,
        ActorUserId = actor,
        CreatedAt = time,
        ActivityType = type,
        FromStatus = from,
        ToStatus = to,
        Submission = submission,
        Review = review
    };

    private static TaskPlanningRevision MakeRevision(SeededTask seeded) => new()
    {
        TaskRequestId = seeded.Task.Id,
        ChangedByUserId = 1,
        RevisionNumber = 2,
        ChangedAt = seeded.CreatedAt.AddHours(2),
        Title = seeded.Task.Title,
        Description = seeded.Task.Description,
        Category = seeded.Task.Category,
        Priority = seeded.Task.Priority,
        DueDate = seeded.Task.DueDate
    };

    private static DateTime Cutoff()
    {
        var now = DateTime.UtcNow;
        return new(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
    }
}
