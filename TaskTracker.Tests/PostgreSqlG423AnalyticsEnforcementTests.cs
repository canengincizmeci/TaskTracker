using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using TaskTracker.Analytics.Worker;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;
using WorkerFixture = TaskTracker.Tests.PostgreSqlAnalyticsWorkerTests.Fixture;

namespace TaskTracker.Tests;

public class PostgreSqlG423AnalyticsEnforcementTests
{
    private const string ParticipationPolicy = SubTaskParticipationConsentEvent.CurrentPolicyVersion;
    private const string CollaborativePolicy = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion;
    private static readonly byte[] DatasetKey = Enumerable.Repeat((byte)0x42, 32).ToArray();
    private const string GitSha = "0123456789abcdef0123456789abcdef01234567";

    [PostgreSqlFact]
    public async Task Two_participants_with_independent_consent_isolate_delivery_and_revocation_purge()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var (workspaceId, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2, 3]);

        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Two participants", Description = "Independent consent", Priority = TaskPriority.Medium,
            AssigneeUserIds = [2, 3]
        }, 1));

        var assignments = await db.SubTaskAssignments.AsNoTracking()
            .Where(a => a.SubTaskId == child.Id)
            .ToDictionaryAsync(a => a.UserId);

        // User 2 grants participation consent; User 3 leaves unconsented.
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, assignments[2].Id, 2);
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = await SubTaskVersionAsync(db, child.Id) }, 2));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "User 2 work" }, 2));

        // Request changes so subtask returns to ChangesRequested, then User 3 starts and submits (unconsented).
        child = Data(await subTasks.ReviewAsync(taskId, child.Id, child.CurrentSubmissionId!.Value, new()
        {
            Version = child.Version, Decision = TaskReviewDecision.ChangesRequested, Feedback = "User 3 turn"
        }, 1));
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = child.Version }, 3));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "User 3 work" }, 3));

        await fixture.DrainAsync();

        // User 2's submission event is delivered; User 3's submission event is awaiting_consent (not delivered).
        await using var countU2 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events
            WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{assignments[2].Id}'
            """);
        Assert.True((long)(await countU2.ExecuteScalarAsync())! >= 1L);

        await using var countU3 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events
            WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{assignments[3].Id}'
            """);
        Assert.Equal(0L, (long)(await countU3.ExecuteScalarAsync())!);

        // Now User 3 grants, drains, then revokes: User 3 is purged while User 2 remains delivered.
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, assignments[3].Id, 3);
        await fixture.DrainAsync();
        Assert.True((long)(await countU3.ExecuteScalarAsync())! >= 1L);

        await RevokeParticipationAsync(db, subTasks, taskId, child.Id, assignments[3].Id, 3);
        await fixture.DrainAsync();

        Assert.Equal(0L, (long)(await countU3.ExecuteScalarAsync())!);
        Assert.True((long)(await countU2.ExecuteScalarAsync())! >= 1L);
    }

    [PostgreSqlFact]
    public async Task Two_assignment_periods_for_same_participant_do_not_carry_over_consent()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var (_, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2]);

        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Reassign same user", Description = "P1 vs P2", Priority = TaskPriority.Medium,
            AssigneeUserIds = [2]
        }, 1));

        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = await SubTaskVersionAsync(db, child.Id) }, 2));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "P1 submission" }, 2));

        // Remove and reassign User 2 -> creates P2.
        child = Data(await subTasks.SetAssignmentsAsync(taskId, child.Id, new() { Version = child.Version, UserIds = [], RemovalReason = "Reassigning for G423 test" }, 1));
        child = Data(await subTasks.SetAssignmentsAsync(taskId, child.Id, new() { Version = child.Version, UserIds = [2] }, 1));
        var p2 = await db.SubTaskAssignments.AsNoTracking()
            .SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2 && a.RemovedAtUtc == null);
        Assert.NotEqual(p1.Id, p2.Id);

        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = child.Version }, 2));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "P2 submission" }, 2));
        await fixture.DrainAsync();

        await using var countP1 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p1.Id}'
            """);
        await using var countP2 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p2.Id}'
            """);
        Assert.True((long)(await countP1.ExecuteScalarAsync())! >= 1L);
        Assert.Equal(0L, (long)(await countP2.ExecuteScalarAsync())!);
    }

    [PostgreSqlFact]
    public async Task Reassignment_after_withdrawal_and_reopening_after_withdrawal_require_fresh_consent()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var (_, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2, 3]);

        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Withdraw & Reopen", Description = "Lifecycle", Priority = TaskPriority.Medium,
            AssigneeUserIds = [2]
        }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = await SubTaskVersionAsync(db, child.Id) }, 2));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "P1 work" }, 2));
        await fixture.DrainAsync();

        // User 2 withdraws P1 and is unassigned; User 3 is assigned (P2).
        await RevokeParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        child = Data(await subTasks.SetAssignmentsAsync(taskId, child.Id, new()
        {
            Version = await SubTaskVersionAsync(db, child.Id), UserIds = [3], RemovalReason = "Reassigning for G423 test"
        }, 1));
        var p2 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 3);
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = child.Version }, 3));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "P2 work" }, 3));
        await fixture.DrainAsync();

        // P1 is purged; P2 is not delivered until User 3 grants.
        await using var countP1 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p1.Id}'
            """);
        await using var countP2 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p2.Id}'
            """);
        Assert.Equal(0L, (long)(await countP1.ExecuteScalarAsync())!);
        Assert.Equal(0L, (long)(await countP2.ExecuteScalarAsync())!);

        // Grant P2, approve, then ReopenAsync -> creates P3 unconsented.
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p2.Id, 3);
        await fixture.DrainAsync();
        Assert.True((long)(await countP2.ExecuteScalarAsync())! >= 1L);

        child = Data(await subTasks.ReviewAsync(taskId, child.Id, child.CurrentSubmissionId!.Value, new()
        {
            Version = await SubTaskVersionAsync(db, child.Id), Decision = TaskReviewDecision.Approved
        }, 1));
        child = Data(await subTasks.ReopenAsync(taskId, child.Id, new() { Version = child.Version }, 1));
        var p3 = await db.SubTaskAssignments.AsNoTracking()
            .SingleAsync(a => a.SubTaskId == child.Id && a.RemovedAtUtc == null);
        Assert.NotEqual(p2.Id, p3.Id);

        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = child.Version }, 3));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "P3 work" }, 3));
        await fixture.DrainAsync();

        await using var countP3 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p3.Id}'
            """);
        Assert.Equal(0L, (long)(await countP3.ExecuteScalarAsync())!);
    }

    [PostgreSqlFact]
    public async Task Edit_view_edit_epoch_change_purges_and_blocks_prior_epoch_consent()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var tasks = TaskRequests(db);
        var sharesOwner = TaskShares(db, 1);
        var sharesUser2 = TaskShares(db, 2);
        var subTasks = SubTasks(db);

        var created = await tasks.AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Personal Edit-View-Edit", Description = "Epoch gate", Category = "G423", MlConsentGranted = true
        }, 1);
        Assert.True(created.Success, created.Message);
        var taskId = await db.TaskRequests.OrderByDescending(t => t.Id).Select(t => t.Id).FirstAsync();
        var user2Name = await db.Users.Where(u => u.Id == 2).Select(u => u.UserName).SingleAsync();

        Assert.True((await sharesOwner.InviteUserToTask(new InviteUserToTaskDto
        {
            TaskRequestId = taskId, Username = user2Name, Permission = TaskPermission.Edit
        })).Success);
        var invId = await db.TaskShareInvitations.OrderByDescending(i => i.Id).Select(i => i.Id).FirstAsync();
        Assert.True((await sharesUser2.RespondToInvitationAsync(invId, true, null)).Success);
        foreach (var actor in new[] { 1, 2 })
            Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = await TaskVersionAsync(db, taskId), Granted = true, PolicyVersion = CollaborativePolicy }, actor)).Success);

        var child = Data(await subTasks.CreateAsync(taskId, Details() with { AssigneeUserId = 2 }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        await fixture.DrainAsync();

        Assert.True(await fixture.CountAsync("events") > 0);

        // Downgrade Edit -> View: closes working-access epoch and emits task.working_access.epoch_reset.
        Assert.True((await sharesOwner.UpdateParticipantPermissionAsync(taskId, 2,
            new() { Permission = TaskPermission.View, Version = await TaskVersionAsync(db, taskId) })).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("events"));

        // Upgrade View -> Edit: E1 consent must NOT authorize E2 without fresh collaborative + participation consent.
        Assert.True((await sharesOwner.UpdateParticipantPermissionAsync(taskId, 2,
            new() { Permission = TaskPermission.Edit, Version = await TaskVersionAsync(db, taskId) })).Success);
        child = Data(await subTasks.AssignAsync(taskId, child.Id,
            new() { Version = await SubTaskVersionAsync(db, child.Id), AssigneeUserId = 2 }, 1));
        var p2 = await db.SubTaskAssignments.AsNoTracking()
            .SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2 && a.RemovedAtUtc == null);
        child = Data(await subTasks.StartAsync(taskId, child.Id,
            new() { Version = await SubTaskVersionAsync(db, child.Id) }, 2));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id,
            new() { Version = child.Version, Content = "E2 without fresh consent" }, 2));
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("events"));

        // Direct CSV also fails closed after Edit -> View -> Edit.
        var dal = new EfTaskMlDatasetDal(db);
        Assert.Empty((await dal.GetAuthorizedSnapshotAsync(1)).Records);

        // Fresh collaborative + participation consent in E2 authorizes new E2 events (but not pre-downgrade E1 events).
        Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(taskId,
            new() { Version = await TaskVersionAsync(db, taskId), Granted = true, PolicyVersion = CollaborativePolicy }, 2)).Success);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p2.Id, 2);
        child = Data(await subTasks.ReviewAsync(taskId, child.Id, child.CurrentSubmissionId!.Value, new()
        {
            Version = await SubTaskVersionAsync(db, child.Id), Decision = TaskReviewDecision.ChangesRequested, Feedback = "Resubmit in E2"
        }, 1));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id,
            new() { Version = child.Version, Content = "E2 with fresh consent" }, 2));
        await fixture.DrainAsync();

        await using var countE2 = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId}
            """);
        Assert.True((long)(await countE2.ExecuteScalarAsync())! >= 1L);
    }

    [PostgreSqlFact]
    public async Task Participant_removal_and_rejoin_requires_fresh_consent_and_blocks_direct_csv()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var tasks = TaskRequests(db);
        var sharesOwner = TaskShares(db, 1);
        var sharesUser2 = TaskShares(db, 2);
        var subTasks = SubTasks(db);

        var created = await tasks.AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Remove & Rejoin", Description = "Personal", Category = "G423", MlConsentGranted = true
        }, 1);
        Assert.True(created.Success, created.Message);
        var taskId = await db.TaskRequests.OrderByDescending(t => t.Id).Select(t => t.Id).FirstAsync();
        var user2Name = await db.Users.Where(u => u.Id == 2).Select(u => u.UserName).SingleAsync();

        Assert.True((await sharesOwner.InviteUserToTask(new InviteUserToTaskDto
        {
            TaskRequestId = taskId, Username = user2Name, Permission = TaskPermission.Edit
        })).Success);
        var inv1Id = await db.TaskShareInvitations.OrderByDescending(i => i.Id).Select(i => i.Id).FirstAsync();
        Assert.True((await sharesUser2.RespondToInvitationAsync(inv1Id, true, null)).Success);
        foreach (var actor in new[] { 1, 2 })
            Assert.True((await tasks.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = await TaskVersionAsync(db, taskId), Granted = true, PolicyVersion = CollaborativePolicy }, actor)).Success);

        var child = Data(await subTasks.CreateAsync(taskId, Details() with { AssigneeUserId = 2 }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        await fixture.DrainAsync();
        Assert.True(await fixture.CountAsync("events") > 0);

        // Remove participant -> closes epoch & purges Analytics DB.
        Assert.True((await sharesOwner.RemoveParticipantAsync(taskId, 2, await TaskVersionAsync(db, taskId))).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("events"));

        // Re-invite & accept without fresh consent -> remains blocked in both Worker and Direct CSV.
        Assert.True((await sharesOwner.InviteUserToTask(new InviteUserToTaskDto
        {
            TaskRequestId = taskId, Username = user2Name, Permission = TaskPermission.Edit
        })).Success);
        var inv2Id = await db.TaskShareInvitations.OrderByDescending(i => i.Id).Select(i => i.Id).FirstAsync();
        Assert.True((await sharesUser2.RespondToInvitationAsync(inv2Id, true, null)).Success);
        await fixture.DrainAsync();
        Assert.Equal(0L, await fixture.CountAsync("events"));
        Assert.Empty((await new EfTaskMlDatasetDal(db).GetAuthorizedSnapshotAsync(1)).Records);
    }

    [PostgreSqlFact]
    public async Task Historical_events_with_missing_assignment_id_or_ambiguous_epochs_fail_closed()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var (_, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2]);
        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, Details() with { AssigneeUserId = 2 }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        await fixture.DrainAsync();

        // 1. Insert a historical SubTaskActivity with AssignmentId = NULL for a participant-scoped action.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SubTaskActivities" ("TaskRequestId", "SubTaskId", "ActorUserId", "ActivityType", "CreatedAt", "AssignmentId")
            VALUES ({taskId}, {child.Id}, 2, 'WorkStarted', {DateTime.UtcNow}, NULL)
            """);

        // Direct CSV must fail closed because of missing AssignmentId.
        var dal = new EfTaskMlDatasetDal(db);
        Assert.Empty((await dal.GetAuthorizedSnapshotAsync(1)).Records);

        // Analytics Worker must suppress the missing-AssignmentId event.
        var claimed = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 20, default);
        var missingAct = Assert.Single(claimed, c => c.EventType == "subtask.activity.WorkStarted");
        var res = await fixture.Delivery.ProcessAsync(missingAct, default);
        Assert.Equal(DeliveryOutcome.Suppressed, res);

        // 2. Unit-level check for ambiguous / overlapping / gap TaskWorkingAccessEpochs.
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var t1 = DateTime.UtcNow.AddMinutes(-5);
        var t2 = DateTime.UtcNow.AddMinutes(-2);
        var epochs = new List<TaskWorkingAccessEpoch>
        {
            new() { Id = 10, TaskRequestId = taskId, UserId = 2, EpochSequence = 1, AccessStartedAtUtc = t0, TransitionType = TaskWorkingAccessEpoch.WorkspaceJoined },
            new() { Id = 11, TaskRequestId = taskId, UserId = 2, EpochSequence = 2, AccessStartedAtUtc = t0, AccessEndedAtUtc = t1, TransitionType = TaskWorkingAccessEpoch.WorkspaceMemberRemoved },
            new() { Id = 12, TaskRequestId = taskId, UserId = 2, EpochSequence = 3, AccessStartedAtUtc = t2, TransitionType = TaskWorkingAccessEpoch.WorkspaceJoined }
        };
        // Event in gap [t1, t2] -> AmbiguousOrGap.
        Assert.Equal(EventWorkingAccessStatus.AmbiguousOrGap,
            CanonicalConsentEligibility.ResolveEventWorkingAccessEpoch(epochs, t1.AddSeconds(30)).Status);
        // Event in closed epoch [t0, t1] -> SupersededEpoch.
        Assert.Equal(EventWorkingAccessStatus.SupersededEpoch,
            CanonicalConsentEligibility.ResolveEventWorkingAccessEpoch(epochs, t0.AddSeconds(30)).Status);
        // Overlapping open epochs -> AmbiguousOrGap.
        var overlapping = new List<TaskWorkingAccessEpoch>
        {
            new() { Id = 20, TaskRequestId = taskId, UserId = 2, EpochSequence = 1, AccessStartedAtUtc = t0, TransitionType = TaskWorkingAccessEpoch.WorkspaceJoined },
            new() { Id = 21, TaskRequestId = taskId, UserId = 2, EpochSequence = 2, AccessStartedAtUtc = t1, TransitionType = TaskWorkingAccessEpoch.WorkspaceJoined }
        };
        Assert.Equal(EventWorkingAccessStatus.AmbiguousOrGap,
            CanonicalConsentEligibility.ResolveEventWorkingAccessEpoch(overlapping, t2).Status);
    }

    [PostgreSqlFact]
    public async Task Concurrent_withdrawal_during_direct_csv_export_and_assignment_removal_during_replay_serialize_safely()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await ExecuteLineageSqlAsync(fixture);
        await using var db = fixture.Source.CreateContext();
        var (workspaceId, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2]);
        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, Details() with { AssigneeUserId = 2 }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        await fixture.DrainAsync();

        // 1. Concurrent withdrawal vs Direct CSV export.
        await using var dbExport = fixture.Source.CreateContext();
        await using var dbWithdraw = fixture.Source.CreateContext();
        var exportTask = Task.Run(async () => await MlDatasets(dbExport).ExportCsvAsync(1, workspaceId));
        var withdrawTask = Task.Run(async () =>
            await SubTasks(dbWithdraw).UpdateParticipationConsentAsync(taskId, child.Id, new()
            {
                AssignmentId = p1.Id,
                Version = await SubTaskVersionAsync(dbWithdraw, child.Id),
                Granted = false,
                PolicyVersion = ParticipationPolicy
            }, 2));

        await Task.WhenAll(exportTask, withdrawTask);
        Assert.True(withdrawTask.Result.Success);

        var audit = await db.MlDatasetExportAudits.AsNoTracking().SingleAsync();
        if (exportTask.Result.Data!.TotalCount == 1)
        {
            // Export committed before withdrawal; subsequent export must return 0 rows.
            var postExport = await MlDatasets(db).ExportCsvAsync(1, workspaceId);
            Assert.Equal(0, postExport.Data!.TotalCount);
        }
        else
        {
            Assert.Equal(0, exportTask.Result.Data!.TotalCount);
            Assert.Equal(0, audit.EligibleRowCount);
        }

        // 2. Concurrent assignment removal during replay / checkpoint capture.
        await using var dbRemove = fixture.Source.CreateContext();
        var cpStore = new KnowledgeCheckpointStore(fixture.Connections);
        var scope = new KnowledgeScope(1, taskId, workspaceId);
        var tRemove = Task.Run(async () =>
            await SubTasks(dbRemove).SetAssignmentsAsync(taskId, child.Id, new()
            {
                Version = await SubTaskVersionAsync(dbRemove, child.Id), UserIds = [], RemovalReason = "Concurrent removal"
            }, 1));
        var tCapture = Task.Run(async () => await cpStore.CaptureAsync(scope));
        await Task.WhenAll(tRemove, tCapture);
        Assert.True(tRemove.Result.Success);
        await fixture.DrainAsync();
        // Revoked period events remain purged.
        await using var cmd = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p1.Id}'
            """);
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
    }

    [PostgreSqlFact]
    public async Task Worker_restart_duplicate_delivery_and_out_of_order_delivery_preserve_purge_and_idempotency()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var (_, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2]);
        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, Details() with { AssigneeUserId = 2 }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = await SubTaskVersionAsync(db, child.Id) }, 2));

        // Capture a claimed pre-revocation event before draining.
        var preClaimed = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 20, default);
        var preWorkStarted = Assert.Single(preClaimed, c => c.EventType == "subtask.activity.WorkStarted");

        // Now revoke participation consent and drain with a fresh worker instance (simulating restart).
        await RevokeParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        var restartStore = new AnalyticsStore(fixture.Connections);
        var restartConsent = new SourceConsent(fixture.Connections);
        var restartDelivery = new EventDelivery(restartConsent, restartStore);
        var restartOutbox = new OutboxStore(fixture.Connections, fixture.Options);

        var revClaimed = await restartOutbox.ClaimAsync(Guid.NewGuid(), 20, default);
        var revEvent = Assert.Single(revClaimed, c => c.EventType == ClaimedEvent.ParticipationRevoked);
        Assert.Equal(DeliveryOutcome.Revoked, await restartDelivery.ProcessAsync(revEvent, default));
        // Duplicate delivery of ParticipationRevoked is idempotent.
        Assert.Equal(DeliveryOutcome.Duplicate, await restartDelivery.ProcessAsync(revEvent, default));

        // Out-of-order late delivery of pre-revocation event after worker restart stays suppressed.
        Assert.Equal(DeliveryOutcome.Suppressed, await restartDelivery.ProcessAsync(preWorkStarted, default));
        await using var countCmd = fixture.Connections.Target.CreateCommand($"""
            SELECT count(*) FROM analytics.events WHERE source_task_id = {taskId} AND payload ->> 'assignmentId' = '{p1.Id}'
            """);
        Assert.Equal(0L, (long)(await countCmd.ExecuteScalarAsync())!);
    }

    [PostgreSqlFact]
    public async Task Dataset_lineage_invalidation_checkpoint_regeneration_direct_csv_and_export_audit_integrity()
    {
        await using var fixture = await WorkerFixture.CreateAsync();
        await ExecuteLineageSqlAsync(fixture);
        await using var db = fixture.Source.CreateContext();
        var (workspaceId, taskId) = await CreateWorkspaceTaskWithConsentAsync(db, [1, 2]);
        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, Details() with { AssigneeUserId = 2 }, 1));
        var p1 = await db.SubTaskAssignments.AsNoTracking().SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 2);
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);

        // Complete the task so CreationDelayLineageAdapter produces a Verified row.
        child = Data(await subTasks.StartAsync(taskId, child.Id, new() { Version = await SubTaskVersionAsync(db, child.Id) }, 2));
        child = Data(await subTasks.SubmitAsync(taskId, child.Id, new() { Version = child.Version, Content = "Done" }, 2));
        child = Data(await subTasks.ReviewAsync(taskId, child.Id, child.CurrentSubmissionId!.Value, new()
        {
            Version = child.Version, Decision = TaskReviewDecision.Approved
        }, 1));
        var taskComplete = await TaskRequests(db).CompleteTaskAsync(taskId, new()
        {
            Version = await TaskVersionAsync(db, taskId)
        }, 1);
        Assert.True(taskComplete.Success, taskComplete.Message);
        await fixture.DrainAsync();

        // Direct CSV & Export Audit before revocation.
        var dal = new EfTaskMlDatasetDal(db);
        var datasetManager = MlDatasets(db);
        var export1 = await datasetManager.ExportCsvAsync(1, workspaceId);
        Assert.True(export1.Success, export1.Message);
        Assert.Equal(1, export1.Data!.TotalCount);
        var audit1 = await db.MlDatasetExportAudits.AsNoTracking().SingleAsync();

        // Capture Checkpoint & Build Lineage.
        var cpStore = new KnowledgeCheckpointStore(fixture.Connections);
        var cpScope = new KnowledgeScope(1, taskId, workspaceId);
        var cp1 = await cpStore.CaptureAsync(cpScope);
        var lineageStore = new DatasetLineageStore(fixture.Connections, DatasetKey, GitSha);
        var scope = new CreationDelayScope(1, workspaceId, taskId);
        var build1 = await lineageStore.BuildCreationDelayAsync(scope, null, cp1.CheckpointId);
        Assert.Equal(DatasetVerificationStatus.Verified, (await lineageStore.VerifyAsync(scope, build1.DatasetBuildId)).VerificationStatus);

        // Revoke participation consent -> invalidates Lineage, old Checkpoint, and Direct CSV.
        await RevokeParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        await fixture.DrainAsync();

        var verifyAfterRevoke = await lineageStore.VerifyAsync(scope, build1.DatasetBuildId);
        Assert.NotEqual(DatasetVerificationStatus.Verified, verifyAfterRevoke.VerificationStatus);
        await Assert.ThrowsAsync<DatasetLineageException>(() => lineageStore.ReadCreationDelayAsync(scope, build1.DatasetBuildId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cpStore.ReadAsync(cpScope, cp1.CheckpointId));
        Assert.Empty((await dal.GetAuthorizedSnapshotAsync(1, workspaceId)).Records);

        // Re-grant participation consent -> regenerate deterministic checkpoint & verify Direct CSV stays blocked (prior revocation).
        await GrantParticipationAsync(db, subTasks, taskId, child.Id, p1.Id, 2);
        await fixture.DrainAsync();
        var cp2 = await cpStore.CaptureAsync(cpScope);
        var cp2Read = await cpStore.ReadAsync(cpScope, cp2.CheckpointId);
        Assert.Equal(cp2.CheckpointId, cp2Read.Checkpoint.CheckpointId);
        Assert.NotEqual(cp1.EventSetSha256, cp2.EventSetSha256);

        // Direct CSV still excludes previously revoked task; audit epoch hash differs if another eligible task is exported.
        Assert.Empty((await dal.GetAuthorizedSnapshotAsync(1, workspaceId)).Records);
        Assert.Equal(1, await db.MlDatasetExportAudits.CountAsync());
        Assert.Equal(64, audit1.ConsentEpochSha256.Length);
    }

    private static async Task<(int WorkspaceId, int TaskId)> CreateWorkspaceTaskWithConsentAsync(
        TaskTrackerDbContext db, int[] memberIds)
    {
        var workspace = new Workspace
        {
            Name = "G423 Workspace",
            Members = memberIds.Select((id, idx) => new WorkspaceMember
            {
                UserId = id, Role = idx == 0 ? WorkspaceRole.Owner : WorkspaceRole.Member, IsActive = true
            }).ToList()
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var tasks = TaskRequests(db);
        var created = Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new WorkspaceTaskCreateDto
        {
            Title = "G423 Task", Description = "Enforcement", Category = "G423", MlConsentGranted = true
        }, 1));
        var taskId = created.Id!.Value;

        foreach (var actor in memberIds)
        {
            var res = await tasks.UpdateCollaborativeMlConsentAsync(taskId, new()
            {
                Version = await TaskVersionAsync(db, taskId), Granted = true, PolicyVersion = CollaborativePolicy
            }, actor);
            Assert.True(res.Success, res.Message);
        }

        return (workspace.Id, taskId);
    }

    private static async Task GrantParticipationAsync(TaskTrackerDbContext db, SubTaskManager subTasks, int taskId, int subTaskId, int assignmentId, int userId)
    {
        var version = await SubTaskVersionAsync(db, subTaskId);
        var res = await subTasks.UpdateParticipationConsentAsync(taskId, subTaskId, new()
        {
            AssignmentId = assignmentId, Version = version, Granted = true, PolicyVersion = ParticipationPolicy
        }, userId);
        Assert.True(res.Success, res.Message);
    }

    private static async Task RevokeParticipationAsync(TaskTrackerDbContext db, SubTaskManager subTasks, int taskId, int subTaskId, int assignmentId, int userId)
    {
        var version = await SubTaskVersionAsync(db, subTaskId);
        var res = await subTasks.UpdateParticipationConsentAsync(taskId, subTaskId, new()
        {
            AssignmentId = assignmentId, Version = version, Granted = false, PolicyVersion = ParticipationPolicy
        }, userId);
        Assert.True(res.Success, res.Message);
    }

    private static Task<long> TaskVersionAsync(TaskTrackerDbContext db, int taskId) =>
        db.TaskRequests.AsNoTracking().Where(t => t.Id == taskId).Select(t => t.Version).SingleAsync();

    private static Task<long> SubTaskVersionAsync(TaskTrackerDbContext db, int subTaskId) =>
        db.SubTasks.AsNoTracking().Where(s => s.Id == subTaskId).Select(s => s.Version).SingleAsync();

    private static async Task ExecuteLineageSqlAsync(WorkerFixture fixture)
    {
        var assembly = typeof(KnowledgeCheckpointStore).Assembly;
        foreach (var suffix in new[] { ".002_knowledge_checkpoints.sql", ".003_dataset_lineage.sql" })
        {
            var name = Assert.Single(assembly.GetManifestResourceNames(), x => x.EndsWith(suffix, StringComparison.Ordinal));
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            await fixture.ExecuteTargetAsync(await reader.ReadToEndAsync());
        }
    }
}
