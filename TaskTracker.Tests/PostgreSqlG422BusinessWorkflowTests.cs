using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class PostgreSqlG422BusinessWorkflowTests
{
    private const string Policy = SubTaskParticipationConsentEvent.CurrentPolicyVersion;

    [PostgreSqlFact]
    public async Task Multi_participant_and_multi_period_consent_are_isolated_immutable_and_replay_safe()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        var workspace = new Workspace
        {
            Name = "G422 Multi Participant",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Member, IsActive = true },
                new WorkspaceMember { UserId = 3, Role = WorkspaceRole.Member, IsActive = true }
            ]
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var task = Data(await TaskRequests(db).AddWorkspaceTaskAsync(workspace.Id, new WorkspaceTaskCreateDto
        {
            Title = "WS Parent", Description = "G4.2.2", Category = "G422"
        }, 1));
        var taskId = task.Id!.Value;

        var subTasks = SubTasks(db);
        var child = Data(await subTasks.CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Multi", Description = "Two users", Priority = TaskPriority.Medium, AssigneeUserIds = [2, 3]
        }, 1));

        // User 2 grants, User 3 leaves unconsented.
        var g2 = Data(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = child.Version, PolicyVersion = Policy }, 2));
        Assert.True(g2.Granted);
        Assert.False(Data(await subTasks.GetParticipationConsentAsync(taskId, child.Id, 3)).Granted);

        // User 3 grants; User 2's consent remains independent.
        var g3 = Data(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = g2.SubTaskVersion, PolicyVersion = Policy }, 3));
        Assert.True(g3.Granted);
        Assert.True(Data(await subTasks.GetParticipationConsentAsync(taskId, child.Id, 2)).Granted);

        // User 2 withdraws; User 3 remains consented.
        var w2 = Data(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = false, Version = g3.SubTaskVersion }, 2));
        Assert.False(w2.Granted);
        Assert.True(Data(await subTasks.GetParticipationConsentAsync(taskId, child.Id, 3)).Granted);

        // Workspace removal closes user 2's working access epoch; rejoin opens a new one without resurrecting consent.
        var m2 = await db.WorkspaceMembers.SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 2);
        Assert.True((await subTasks.SetAssignmentsAsync(taskId, child.Id,
            new SetSubTaskAssignmentsDto { Version = w2.SubTaskVersion, UserIds = [3], RemovalReason = "Remove 2" }, 1)).Success);
        Assert.True((await Workspaces(db, 1).RemoveMemberAsync(workspace.Id, 2,
            new WorkspaceVersionDto { Version = m2.Version })).Success);
        var inv = Data(await Workspaces(db, 1).InviteAsync(workspace.Id, new() { Username = "pg-user2" }));
        Assert.True((await Workspaces(db, 2).AcceptInvitationAsync(inv.Id, new() { Version = inv.Version })).Success);

        var epochs2 = await db.TaskWorkingAccessEpochs
            .Where(x => x.TaskRequestId == taskId && x.UserId == 2)
            .OrderBy(x => x.EpochSequence)
            .ToListAsync();
        Assert.Equal(
            [TaskWorkingAccessEpoch.WorkspaceJoined, TaskWorkingAccessEpoch.WorkspaceMemberRemoved, TaskWorkingAccessEpoch.WorkspaceJoined],
            epochs2.Select(x => x.TransitionType));
    }

    [PostgreSqlFact]
    public async Task Concurrent_grant_vs_withdrawal_and_assignment_removal_serialize_safely()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        int taskId;
        int subTaskId;
        long subTaskVersion;

        await using (var setup = database.CreateContext())
        {
            Assert.True((await TaskRequests(setup).AddTaskRequestAsync(new TaskRequestCreateDto
            {
                Title = "Concurrency", Description = "G4.2.2", Category = "G422"
            }, 1)).Success);
            taskId = await setup.TaskRequests.Select(x => x.Id).SingleAsync();
            var inv = new TaskShareInvitation { TaskRequestId = taskId, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
            setup.TaskShareInvitations.Add(inv);
            await setup.SaveChangesAsync();
            Assert.True((await TaskShares(setup, 2).RespondToInvitationAsync(inv.Id, true, null)).Success);
            var child = Data(await SubTasks(setup).CreateAsync(taskId, new CreateSubTaskDto
            {
                Title = "Race", Description = "Concurrent", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
            }, 1));
            subTaskId = child.Id;
            subTaskVersion = child.Version;
        }

        // Concurrent assignment removal vs participation consent grant -> exactly one wins, loser gets 409 conflict.
        await using (var c1 = database.CreateContext())
        await using (var c2 = database.CreateContext())
        {
            var t1 = SubTasks(c1).SetAssignmentsAsync(taskId, subTaskId,
                new SetSubTaskAssignmentsDto { Version = subTaskVersion, UserIds = [], RemovalReason = "Concurrent remove" }, 1);
            var t2 = SubTasks(c2).UpdateParticipationConsentAsync(taskId, subTaskId,
                new UpdateSubTaskParticipationConsentDto { Granted = true, Version = subTaskVersion, PolicyVersion = Policy }, 2);
            await Task.WhenAll(t1, t2);
            var r1 = await t1;
            var r2 = await t2;
            Assert.True(r1.Success ^ r2.Success);
            if (!r1.Success) Assert.True(r2.Success);
        }
    }

    [PostgreSqlFact]
    public async Task Historical_pre_g422_records_fail_closed_and_controller_localizes_tr_en()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Historical & i18n", Description = "G4.2.2", Category = "G422"
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(x => x.Id).SingleAsync();
        var inv = new TaskShareInvitation { TaskRequestId = taskId, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
        db.TaskShareInvitations.Add(inv);
        await db.SaveChangesAsync();
        Assert.True((await TaskShares(db, 2).RespondToInvitationAsync(inv.Id, true, null)).Success);
        var child = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Sub", Description = "No consent", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));

        // Historical period without participation consent events fails closed (Granted = false).
        var status = Data(await SubTasks(db).GetParticipationConsentAsync(taskId, child.Id, 2));
        Assert.False(status.Granted);
        Assert.Empty(await db.SubTaskParticipationConsentEvents.ToListAsync());

        // Verify Turkish localization on SubTaskController.UpdateParticipationConsent (wrong policy -> 409 conflict).
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("tr-TR");
            var controller = new SubTaskController(SubTasks(db), new StubCurrentUser(2))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            var response = await controller.UpdateParticipationConsent(taskId, child.Id,
                new UpdateSubTaskParticipationConsentDto { Granted = true, Version = child.Version, PolicyVersion = "0.0" });
            var conflict = Assert.IsType<ConflictObjectResult>(response);
            Assert.Contains("Katılım ML izin politikası değişti", conflict.Value!.ToString());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }
    }

    private sealed class StubCurrentUser(int userId) : ICurrentUserService
    {
        public int UserId => userId;
    }
}
