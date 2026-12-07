using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class PostgreSqlCollaborativeMlConsentTests
{
    private const string Policy = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion;

    [PostgreSqlFact]
    public async Task Invitation_opt_in_is_optional_recipient_only_atomic_and_never_replayed()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var taskId = await CreateTaskAsync(context, "Invitation");
        var inviting = await InviteAsync(context, taskId, 2);
        var other = await InviteAsync(context, taskId, 3);
        var recipient = TaskShares(context, 2);
        Assert.Equal(Policy, Data(await recipient.GetInvitationAsync(inviting.Id)).CollaborativeMlConsentPolicyVersion);
        Assert.False((await TaskShares(context, 1).RespondToInvitationAsync(inviting.Id, true, null, Policy)).Success);
        Assert.IsAssignableFrom<IConflictResult>(await recipient.RespondToInvitationAsync(inviting.Id, true, null, "1.0"));
        Assert.Empty(await context.TaskCollaborativeMlConsentEvents.ToListAsync());
        Assert.Empty(await context.TaskShares.ToListAsync());

        await context.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "TaskCollaborativeMlConsentEvents" ADD CONSTRAINT "RejectTestConsent" CHECK (FALSE) NOT VALID
            """);
        Assert.False((await recipient.RespondToInvitationAsync(inviting.Id, true, "With consent", Policy)).Success);
        await context.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "TaskCollaborativeMlConsentEvents" DROP CONSTRAINT "RejectTestConsent"
            """);
        Assert.Equal(TaskShareInvitationStatus.Pending, (await context.TaskShareInvitations.AsNoTracking()
            .SingleAsync(x => x.Id == inviting.Id)).Status);
        Assert.Empty(await context.TaskShares.ToListAsync());
        Assert.Empty(await context.TaskCollaborativeMlConsentEvents.ToListAsync());

        Assert.True((await recipient.RespondToInvitationAsync(inviting.Id, true, "With consent", Policy)).Success);
        var accepted = await context.TaskShareInvitations.AsNoTracking().SingleAsync(x => x.Id == inviting.Id);
        var audit = await context.TaskCollaborativeMlConsentEvents.AsNoTracking().SingleAsync();
        Assert.Equal((taskId, 2, true, Policy), (audit.TaskRequestId, audit.ActorUserId, audit.Granted, audit.PolicyVersion));
        Assert.Equal(DateTimeKind.Utc, audit.OccurredAtUtc.Kind);
        Assert.Equal(accepted.RespondedAt, audit.OccurredAtUtc);
        Assert.Equal(audit.OccurredAtUtc, audit.AccessStartedAtUtc);

        Assert.True((await TaskShares(context, 3).RespondToInvitationAsync(other.Id, true, null)).Success);
        Assert.Equal(2, await context.TaskShares.CountAsync());
        Assert.Single(await context.TaskCollaborativeMlConsentEvents.ToListAsync());
        Assert.True(await DecideAsync(context, taskId, 2, false));
        Assert.True((await recipient.RespondToInvitationAsync(inviting.Id, true, null, Policy)).Success);
        Assert.Equal([true, false], await context.TaskCollaborativeMlConsentEvents.OrderBy(x => x.Id)
            .Select(x => x.Granted).ToListAsync());

        var rejectedTaskId = await CreateTaskAsync(context, "Reject");
        var rejectedInvitation = await InviteAsync(context, rejectedTaskId, 2);
        Assert.True((await recipient.RespondToInvitationAsync(rejectedInvitation.Id, false, null, Policy)).Success);
        Assert.False(await context.TaskShares.AnyAsync(x => x.TaskRequestId == rejectedTaskId));
        Assert.False(await context.TaskCollaborativeMlConsentEvents.AnyAsync(x => x.TaskRequestId == rejectedTaskId));
    }

    [PostgreSqlFact]
    public async Task Export_requires_current_policy_and_each_historical_contributor_for_this_task()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var taskId = await CreateTaskAsync(context, "Collaborative");
        var otherTaskId = await CreateTaskAsync(context, "Independent");
        var unrelated = await InviteAsync(context, otherTaskId, 3);
        Assert.True((await TaskShares(context, 3).RespondToInvitationAsync(unrelated.Id, true, null, Policy)).Success);
        await JoinAsync(context, taskId, 2, Policy);
        await JoinAsync(context, taskId, 3);
        Assert.True((await Create(context).SendMessageAsync(taskId, 2, "private collaborator message")).Success);
        var childService = SubTasks(context);
        var child = Data(await childService.CreateAsync(taskId, Details() with { AssigneeUserId = 3 }, 1));
        var childAssignment = await context.SubTaskAssignments.AsNoTracking()
            .SingleAsync(a => a.SubTaskId == child.Id && a.UserId == 3 && a.RemovedAtUtc == null);
        var partConsent = await childService.UpdateParticipationConsentAsync(taskId, child.Id, new()
        {
            AssignmentId = childAssignment.Id,
            Version = child.Version,
            Granted = true,
            PolicyVersion = SubTaskParticipationConsentEvent.CurrentPolicyVersion
        }, 3);
        Assert.True(partConsent.Success, partConsent.Message);
        Assert.True((await childService.DeleteAsync(taskId, child.Id, Version(partConsent.Data!.SubTaskVersion), 1)).Success);

        var dataset = MlDatasets(context);
        Assert.DoesNotContain(Data(await dataset.ExportCsvAsync(1)).Rows, x => x.TaskId == taskId);
        Assert.True(await DecideAsync(context, taskId, 1));
        Assert.DoesNotContain(Data(await dataset.AnalyzeEligibilityAsync(1)), x => x.TaskId == taskId);
        var currentVersion = await VersionAsync(context, taskId);
        Assert.IsAssignableFrom<IConflictResult>(await TaskRequests(context).UpdateCollaborativeMlConsentAsync(taskId,
            new() { Granted = true, Version = currentVersion, PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion }, 3));
        Assert.True(await DecideAsync(context, taskId, 3));
        Assert.True(Data(await TaskRequests(context).GetTaskById(taskId, 3)).CollaborativeMlConsent!.Granted);
        Assert.Null(Data(await TaskRequests(context).GetTaskById(taskId, 3)).MlConsent);
        Assert.Contains(Data(await dataset.ExportCsvAsync(1)).Rows, x => x.TaskId == taskId);
        var otherExport = Data(await dataset.ExportCsvAsync(2));
        Assert.Equal(taskId, Assert.Single(otherExport.Rows).TaskId);
        Assert.DoesNotContain("private collaborator message", otherExport.CsvContent);

        context.TaskCollaborativeMlConsentEvents.Add(new TaskCollaborativeMlConsentEvent
        {
            TaskRequestId = taskId, ActorUserId = 2, Granted = true, OccurredAtUtc = DateTime.UtcNow,
            AccessStartedAtUtc = (await context.TaskShares.AsNoTracking()
                .SingleAsync(x => x.TaskRequestId == taskId && x.SharedWithUserId == 2)).SharedAt!.Value,
            PolicyVersion = "superseded-policy"
        });
        await context.SaveChangesAsync();
        Assert.Empty(Data(await dataset.ExportCsvAsync(2)).Rows);
        Assert.True(await DecideAsync(context, taskId, 2));
        Assert.Single(Data(await dataset.ExportCsvAsync(2)).Rows);

        var beforeWithdrawal = await VersionAsync(context, taskId);
        Assert.True(await DecideAsync(context, taskId, 2, false));
        Assert.IsAssignableFrom<IConflictResult>(await TaskRequests(context).UpdateCollaborativeMlConsentAsync(taskId,
            new() { Granted = true, Version = beforeWithdrawal, PolicyVersion = Policy }, 2));
        Assert.Empty(Data(await dataset.ExportCsvAsync(2)).Rows);
        Assert.DoesNotContain(Data(await dataset.ExportCsvAsync(3, eligibleOnly: false)).Rows, x => x.TaskId == taskId);
        Assert.DoesNotContain(Data(await dataset.AnalyzeEligibilityAsync(1)), x => x.TaskId == taskId);
        var count = await context.TaskCollaborativeMlConsentEvents.CountAsync();
        Assert.True(await DecideAsync(context, taskId, 2, false));
        Assert.Equal(count, await context.TaskCollaborativeMlConsentEvents.CountAsync());

        Assert.True(await DecideAsync(context, taskId, 2));
        Assert.True((await TaskShares(context, 1).RemoveParticipantAsync(taskId, 2, await VersionAsync(context, taskId))).Success);
        Assert.DoesNotContain(Data(await dataset.ExportCsvAsync(1)).Rows, x => x.TaskId == taskId);
        await JoinAsync(context, taskId, 2);
        Assert.False(Data(await TaskRequests(context).GetTaskById(taskId, 2)).CollaborativeMlConsent!.Granted);
        Assert.Empty(Data(await dataset.ExportCsvAsync(2)).Rows);
    }

    [PostgreSqlFact]
    public async Task Workspace_delegation_requires_task_specific_grants_and_rejoining_requires_a_new_grant()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var workspace = new Workspace
        {
            Name = "ML workspace",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Member }
            ]
        };
        context.Workspaces.Add(workspace);
        await context.SaveChangesAsync();
        var tasks = TaskRequests(context);
        var task = Data(await tasks.AddWorkspaceTaskAsync(workspace.Id, new WorkspaceTaskCreateDto
        {
            Title = "Workspace task", Description = "Assigned when created", Category = "Tests",
            MlConsentGranted = true, AssigneeUserId = 2
        }, 1));
        var taskId = Assert.IsType<int>(task.Id);
        var dataset = MlDatasets(context);
        Assert.False((await tasks.GetTaskById(taskId, 3)).Success);
        Assert.False(await DecideAsync(context, taskId, 3));
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
        Assert.True(await DecideAsync(context, taskId, 1));
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
        Assert.True(await DecideAsync(context, taskId, 2));
        Assert.Equal(taskId, Assert.Single(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows).TaskId);
        Assert.True(await DecideAsync(context, taskId, 1, false));
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
        Assert.True(await DecideAsync(context, taskId, 1));

        Assert.True((await tasks.UpdateMlConsentAsync(taskId,
            new() { Granted = false, Version = await VersionAsync(context, taskId) }, 1)).Success);
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
        Assert.True((await tasks.UpdateMlConsentAsync(taskId,
            new() { Granted = true, Version = await VersionAsync(context, taskId), PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion }, 1)).Success);
        Assert.True((await tasks.UnassignTaskAsync(taskId, new() { Version = await VersionAsync(context, taskId) }, 1)).Success);
        var member = workspace.Members.Single(x => x.UserId == 2);
        Assert.True((await Workspaces(context, 1).RemoveMemberAsync(workspace.Id, 2,
            new WorkspaceVersionDto { Version = member.Version })).Success);
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
        Assert.False((await dataset.ExportCsvAsync(2, workspace.Id)).Success);
        Assert.False(await DecideAsync(context, taskId, 2));

        var reinvite = Data(await Workspaces(context, 1).InviteAsync(workspace.Id, new() { Username = "pg-user2" }));
        Assert.True((await Workspaces(context, 2).AcceptInvitationAsync(reinvite.Id, new() { Version = reinvite.Version })).Success);
        Assert.False(Data(await tasks.GetTaskById(taskId, 2)).CollaborativeMlConsent!.Granted);
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
        Assert.True(await DecideAsync(context, taskId, 2));
        // G4-F01: Prior revocation and membership invalidation fence the earlier planning snapshot out of direct CSV export.
        Assert.Empty(Data(await dataset.ExportCsvAsync(1, workspace.Id)).Rows);
    }

    [PostgreSqlFact]
    public async Task Migration_keeps_legacy_owner_consent_and_enforces_append_only_history()
    {
        const string previous = "20261130101313_AddSubTaskPlanningHistory";
        await using var database = await PostgreSqlTestDatabase.CreateAsync(previous);
        await using var context = database.CreateContext();
        var taskId = await CreateTaskAsync(context, "Legacy");
        var otherId = await CreateTaskAsync(context, "Legacy collaboration");
        var legacy = await context.TaskRequests.SingleAsync(x => x.Id == otherId);
        legacy.Visibility = TaskVisibility.Public;
        await context.SaveChangesAsync();
        // Legacy invitation acceptance adds only access. The existing message is evidence of collaboration.
        var invitation = await InviteAsync(context, otherId, 2);
        Assert.True((await TaskShares(context, 2).AcceptTaskInvitationAsync(invitation.Id)).Success);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TaskMessages" ("TaskRequestId", "SenderUserId", "Content", "DeliveryFileCount")
            VALUES ({otherId}, 2, 'legacy contribution', 0)
            """);

        await context.Database.MigrateAsync();
        Assert.Equal(2, await context.TaskMlConsentEvents.CountAsync());
        Assert.Empty(await context.TaskCollaborativeMlConsentEvents.ToListAsync());
        Assert.Null(Data(await TaskRequests(context).GetTaskById(otherId, 3)).CollaborativeMlConsent);
        Assert.False(await DecideAsync(context, otherId, 3));
        Assert.Equal(taskId, Assert.Single(Data(await MlDatasets(context).ExportCsvAsync(1)).Rows).TaskId);
        Assert.True(await DecideAsync(context, otherId, 2));
        Assert.Equal(taskId, Assert.Single(Data(await MlDatasets(context).ExportCsvAsync(1)).Rows).TaskId);

        foreach (var command in new[]
        {
            "UPDATE \"TaskCollaborativeMlConsentEvents\" SET \"Granted\" = FALSE",
            "DELETE FROM \"TaskCollaborativeMlConsentEvents\"",
            "TRUNCATE \"TaskCollaborativeMlConsentEvents\""
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync(command));
            Assert.Equal("55000", error.SqlState);
        }

        await context.Database.MigrateAsync(previous);
        Assert.Equal(2, await context.TaskRequests.CountAsync());
        Assert.Equal(2, await context.TaskMlConsentEvents.CountAsync());
        await context.Database.MigrateAsync();
        Assert.Empty(await context.TaskCollaborativeMlConsentEvents.ToListAsync());
    }

    private static async Task<int> CreateTaskAsync(TaskTrackerDbContext context, string title)
    {
        Assert.True((await TaskRequests(context).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = title, Description = "ML consent data", Category = "Tests", MlConsentGranted = true
        }, 1)).Success);
        return await context.TaskRequests.Where(x => x.Title == title).Select(x => x.Id).SingleAsync();
    }

    private static async Task<TaskShareInvitation> InviteAsync(TaskTrackerDbContext context, int taskId, int userId)
    {
        var invitation = new TaskShareInvitation
        {
            TaskRequestId = taskId, InvitedUserId = userId, InvitedByUserId = 1, Permission = TaskPermission.Edit
        };
        context.TaskShareInvitations.Add(invitation);
        await context.SaveChangesAsync();
        return invitation;
    }

    private static async Task JoinAsync(TaskTrackerDbContext context, int taskId, int userId, string? policy = null)
    {
        var invitation = await InviteAsync(context, taskId, userId);
        Assert.True((await TaskShares(context, userId).RespondToInvitationAsync(invitation.Id, true, null, policy)).Success);
    }

    private static Task<long> VersionAsync(TaskTrackerDbContext context, int taskId) =>
        context.TaskRequests.Where(x => x.Id == taskId).Select(x => x.Version).SingleAsync();

    private static async Task<bool> DecideAsync(TaskTrackerDbContext context, int taskId, int userId, bool granted = true) =>
        (await TaskRequests(context).UpdateCollaborativeMlConsentAsync(taskId,
            new() { Granted = granted, Version = await VersionAsync(context, taskId), PolicyVersion = Policy }, userId)).Success;
}
