using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class PostgreSqlG421PersistenceTests
{
    [PostgreSqlFact]
    public async Task Participation_periods_are_independently_referenced_and_composite_fk_enforced()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Period persistence", Description = "G4.2.1", Category = "G421", MlConsentGranted = true
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(x => x.Id).SingleAsync();

        var share = new TaskShare { TaskRequestId = taskId, SharedWithUserId = 2, Permission = TaskPermission.Edit };
        db.TaskShares.Add(share);
        await db.SaveChangesAsync();

        var child1 = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Child 1", Description = "First subtask", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));
        var child2 = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Child 2", Description = "Second subtask", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));

        var period1 = await db.SubTaskAssignments.SingleAsync(x => x.SubTaskId == child1.Id && x.UserId == 2);
        // Remove and reassign user 2 on child1 to create a second distinct assignment period.
        Assert.True((await SubTasks(db).SetAssignmentsAsync(taskId, child1.Id,
            new SetSubTaskAssignmentsDto { Version = child1.Version, UserIds = [], RemovalReason = "Rotate" }, 1)).Success);
        var child1After = Data(await SubTasks(db).GetAsync(taskId, child1.Id, 1));
        Assert.True((await SubTasks(db).SetAssignmentsAsync(taskId, child1.Id,
            new SetSubTaskAssignmentsDto { Version = child1After.Version, UserIds = [2] }, 1)).Success);
        var period2 = await db.SubTaskAssignments.SingleAsync(x => x.SubTaskId == child1.Id && x.UserId == 2 && x.RemovedAtUtc == null);
        Assert.NotEqual(period1.Id, period2.Id);

        var epoch = new TaskWorkingAccessEpoch
        {
            TaskRequestId = taskId,
            UserId = 2,
            EpochSequence = 1,
            AccessStartedAtUtc = DateTime.UtcNow,
            TransitionType = TaskWorkingAccessEpoch.InvitationAccepted,
            SourceTransitionType = "TaskShareInvitations",
            SourceTransitionId = 1
        };
        db.TaskWorkingAccessEpochs.Add(epoch);
        await db.SaveChangesAsync();

        var consent1 = new SubTaskParticipationConsentEvent
        {
            TaskRequestId = taskId,
            SubTaskId = child1.Id,
            SubTaskAssignmentId = period1.Id,
            ActorUserId = 2,
            WorkingAccessEpochId = epoch.Id,
            Granted = true,
            EventType = SubTaskParticipationConsentEvent.EventGranted,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            OccurredAtUtc = DateTime.UtcNow
        };
        var consent2 = new SubTaskParticipationConsentEvent
        {
            TaskRequestId = taskId,
            SubTaskId = child1.Id,
            SubTaskAssignmentId = period2.Id,
            ActorUserId = 2,
            WorkingAccessEpochId = epoch.Id,
            Granted = false,
            EventType = SubTaskParticipationConsentEvent.EventRevoked,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            OccurredAtUtc = DateTime.UtcNow
        };
        db.SubTaskParticipationConsentEvents.AddRange(consent1, consent2);
        await db.SaveChangesAsync();

        var loaded = await db.SubTaskParticipationConsentEvents.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal([period1.Id, period2.Id], loaded.Select(x => x.SubTaskAssignmentId));

        // Mismatched actor user for period2 must fail composite FK (23503).
        db.SubTaskParticipationConsentEvents.Add(new SubTaskParticipationConsentEvent
        {
            TaskRequestId = taskId,
            SubTaskId = child1.Id,
            SubTaskAssignmentId = period2.Id,
            ActorUserId = 3,
            Granted = true,
            EventType = SubTaskParticipationConsentEvent.EventGranted,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            OccurredAtUtc = DateTime.UtcNow
        });
        var wrongActor = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23503", Assert.IsType<PostgresException>(wrongActor.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Mismatched subtaskId for period2 must fail composite FK (23503).
        db.SubTaskParticipationConsentEvents.Add(new SubTaskParticipationConsentEvent
        {
            TaskRequestId = taskId,
            SubTaskId = child2.Id,
            SubTaskAssignmentId = period2.Id,
            ActorUserId = 2,
            Granted = true,
            EventType = SubTaskParticipationConsentEvent.EventGranted,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            OccurredAtUtc = DateTime.UtcNow
        });
        var wrongSubTask = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23503", Assert.IsType<PostgresException>(wrongSubTask.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Duplicate (TaskRequestId, UserId, EpochSequence) must fail unique constraint (23505).
        db.TaskWorkingAccessEpochs.Add(new TaskWorkingAccessEpoch
        {
            TaskRequestId = taskId,
            UserId = 2,
            EpochSequence = 1,
            AccessStartedAtUtc = DateTime.UtcNow,
            TransitionType = TaskWorkingAccessEpoch.PermissionUpgraded
        });
        var dupEpoch = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23505", Assert.IsType<PostgresException>(dupEpoch.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Check constraint rejects mismatched Granted/EventType (23514).
        db.SubTaskParticipationConsentEvents.Add(new SubTaskParticipationConsentEvent
        {
            TaskRequestId = taskId,
            SubTaskId = child1.Id,
            SubTaskAssignmentId = period2.Id,
            ActorUserId = 2,
            Granted = true,
            EventType = SubTaskParticipationConsentEvent.EventRevoked,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            OccurredAtUtc = DateTime.UtcNow
        });
        var badCheck = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal("23514", Assert.IsType<PostgresException>(badCheck.InnerException).SqlState);
    }

    [PostgreSqlFact]
    public async Task Append_only_triggers_and_ef_guards_reject_update_delete_and_truncate()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Immutability", Description = "G4.2.1", Category = "G421"
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(x => x.Id).SingleAsync();
        db.TaskShares.Add(new TaskShare { TaskRequestId = taskId, SharedWithUserId = 2, Permission = TaskPermission.Edit });
        await db.SaveChangesAsync();
        var child = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Child", Description = "Immutable", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));
        var period = await db.SubTaskAssignments.SingleAsync(x => x.SubTaskId == child.Id && x.UserId == 2);

        var epoch = new TaskWorkingAccessEpoch
        {
            TaskRequestId = taskId,
            UserId = 2,
            EpochSequence = 1,
            AccessStartedAtUtc = DateTime.UtcNow,
            TransitionType = TaskWorkingAccessEpoch.InvitationAccepted
        };
        db.TaskWorkingAccessEpochs.Add(epoch);
        await db.SaveChangesAsync();

        var consent = new SubTaskParticipationConsentEvent
        {
            TaskRequestId = taskId,
            SubTaskId = child.Id,
            SubTaskAssignmentId = period.Id,
            ActorUserId = 2,
            WorkingAccessEpochId = epoch.Id,
            Granted = true,
            EventType = SubTaskParticipationConsentEvent.EventGranted,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion,
            OccurredAtUtc = DateTime.UtcNow
        };
        db.SubTaskParticipationConsentEvents.Add(consent);
        await db.SaveChangesAsync();

        // EF Core guards
        db.Entry(epoch).Property(x => x.AccessEndedAtUtc).CurrentValue = DateTime.UtcNow;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.SubTaskParticipationConsentEvents.Remove(consent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        // PostgreSQL triggers (55000)
        foreach (var sql in new[]
        {
            """UPDATE "TaskWorkingAccessEpochs" SET "EpochSequence" = 2""",
            """DELETE FROM "TaskWorkingAccessEpochs" """,
            """TRUNCATE "TaskWorkingAccessEpochs" CASCADE""",
            """UPDATE "SubTaskParticipationConsentEvents" SET "Granted" = FALSE""",
            """DELETE FROM "SubTaskParticipationConsentEvents" """,
            """TRUNCATE "SubTaskParticipationConsentEvents" """
        })
        {
            var err = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal("55000", err.SqlState);
        }
    }

    [PostgreSqlFact]
    public async Task Upgrade_and_rollback_preserve_historical_assignments_audits_and_outbox_without_fabrication()
    {
        const string previous = "20261206102629_AddPhaseG41ConsentAndExportHardening";
        await using var database = await PostgreSqlTestDatabase.CreateAsync(previous);
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Pre-G421", Description = "Historical", Category = "G421", MlConsentGranted = true
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(x => x.Id).SingleAsync();
        db.TaskShares.Add(new TaskShare { TaskRequestId = taskId, SharedWithUserId = 2, Permission = TaskPermission.Edit });
        await db.SaveChangesAsync();
        var child = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Historical child", Description = "Keep intact", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));
        Assert.NotNull(child);
        Assert.True((await MlDatasets(db).ExportCsvAsync(1)).Success);

        var outboxBefore = await db.AnalyticsOutboxMessages.CountAsync();
        var auditsBefore = await db.MlDatasetExportAudits.CountAsync();
        var assignmentsBefore = await db.SubTaskAssignments.CountAsync();

        await db.Database.MigrateAsync();
        Assert.Empty(await db.TaskWorkingAccessEpochs.AsNoTracking().ToListAsync());
        Assert.Empty(await db.SubTaskParticipationConsentEvents.AsNoTracking().ToListAsync());
        Assert.Equal(outboxBefore, await db.AnalyticsOutboxMessages.CountAsync());
        Assert.Equal(auditsBefore, await db.MlDatasetExportAudits.CountAsync());
        Assert.Equal(assignmentsBefore, await db.SubTaskAssignments.CountAsync());

        await db.Database.MigrateAsync(previous);
        Assert.Equal(assignmentsBefore, await db.SubTaskAssignments.CountAsync());
        await db.Database.MigrateAsync();
    }

    [PostgreSqlFact]
    public async Task G41_fix_a_removed_and_reinvited_personal_contributor_without_revocation_is_excluded_from_csv()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Personal removal", Description = "Contributor removed then reinvited", Category = "G421", MlConsentGranted = true
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(x => x.Id).SingleAsync();

        var invite1 = new TaskShareInvitation { TaskRequestId = taskId, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
        db.TaskShareInvitations.Add(invite1);
        await db.SaveChangesAsync();
        Assert.True((await TaskShares(db, 2).RespondToInvitationAsync(
            invite1.Id, true, null, TaskCollaborativeMlConsentEvent.CurrentPolicyVersion)).Success);
        Assert.True((await Create(db).SendMessageAsync(taskId, 2, "Contribution before removal")).Success);

        var version = await db.TaskRequests.Where(x => x.Id == taskId).Select(x => x.Version).SingleAsync();
        Assert.True((await TaskRequests(db).UpdateCollaborativeMlConsentAsync(taskId,
            new() { Granted = true, Version = version, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion }, 1)).Success);

        version = await db.TaskRequests.Where(x => x.Id == taskId).Select(x => x.Version).SingleAsync();
        Assert.True((await TaskShares(db, 1).RemoveParticipantAsync(taskId, 2, version)).Success);

        // Re-invite user 2 with fresh consent (never explicitly revoking prior consent).
        var invite2 = new TaskShareInvitation { TaskRequestId = taskId, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
        db.TaskShareInvitations.Add(invite2);
        await db.SaveChangesAsync();
        Assert.True((await TaskShares(db, 2).RespondToInvitationAsync(
            invite2.Id, true, null, TaskCollaborativeMlConsentEvent.CurrentPolicyVersion)).Success);

        Assert.Empty(SubTaskWorkflowTests.Data(await MlDatasets(db).ExportCsvAsync(1)).Rows);
    }

    [PostgreSqlFact]
    public async Task G41_fix_b_lock_timeout_55P03_returns_503_with_retry_after()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        int taskId;
        await using (var setup = database.CreateContext())
        {
            Assert.True((await TaskRequests(setup).AddTaskRequestAsync(new TaskRequestCreateDto
            {
                Title = "Lock timeout", Description = "55P03 check", Category = "G421", MlConsentGranted = true
            }, 1)).Success);
            taskId = await setup.TaskRequests.Select(x => x.Id).SingleAsync();
        }

        await using var blocker = database.CreateContext();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        await blocker.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM "TaskRequests" WHERE "Id" = {taskId} FOR NO KEY UPDATE
            """);

        await using var callerDb = database.CreateContext();
        var controller = new MlDatasetController(MlDatasets(callerDb), new StubCurrentUser(1))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.ExportCsv();
        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, objectResult.StatusCode);
        Assert.Equal("2", controller.Response.Headers["Retry-After"].ToString());
        Assert.Equal(TaskMlDatasetManager.ExportTemporarilyUnavailable, objectResult.Value);

        await tx.RollbackAsync();
    }

    private sealed class StubCurrentUser(int userId) : ICurrentUserService
    {
        public int UserId => userId;
    }
}
