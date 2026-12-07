using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;
using TaskTracker.Entities.DTOs;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Tests;

public class InvitationTests
{
    private sealed class BeforeSave : SaveChangesInterceptor
    {
        public Func<Task>? Action { get; set; }
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Action is not null) { var action = Action; Action = null; await action(); }
            return result;
        }
    }
    private sealed class CurrentUser(int id) : ICurrentUserService { public int UserId => id; }
    private sealed class Realtime(bool fail) : IRealtimeNotificationService
    {
        public Task SendNotificationAsync(int id, NotificationDto dto) => fail
            ? Task.FromException(new IOException("Simulated delivery failure")) : Task.CompletedTask;
    }
    private static TaskShareManager Manager(TaskTrackerDbContext context, int userId = 2, bool failRealtime = false)
    {
        var uow = new UnitOfWork(context);
        var user = new CurrentUser(userId);
        return new TaskShareManager(uow, new EfTaskShareDal(context), user, new TaskInvitationOutbox(uow),
            new NotificationManager(uow, user, new Realtime(failRealtime), NullLogger<NotificationManager>.Instance),
            NullLogger<TaskShareManager>.Instance,
            new TaskActivityWriter(uow), TaskCollaborationTestServices.Create(context), new IdentityNormalizer(),
            new EfSubTaskDal(context));
    }
    private static async Task Seed(TaskTrackerDbContext context, bool expired = false, TaskPermission permission = TaskPermission.Edit)
    {
        context.TaskRequests.Add(TestDatabase.Task());
        context.TaskShareInvitations.Add(new TaskShareInvitation
        {
            Id = 1, TaskRequestId = 1, InvitedByUserId = 1, InvitedUserId = 2, Permission = permission,
            ExpiresAt = DateTime.UtcNow.AddDays(expired ? -1 : 1)
        });
        await context.SaveChangesAsync();
    }

    [PostgreSqlTheory]
    [InlineData("Cancelled")]
    [InlineData("Accepted")]
    [InlineData("Rejected")]
    [InlineData("Expired")]
    public async Task Invitation_history_does_not_disclose_task_details_without_current_access(string historicalStatus)
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        await Seed(context);
        var task = await context.TaskRequests.SingleAsync();
        var invitation = await context.TaskShareInvitations.SingleAsync();
        invitation.Message = "Private planning note";
        await context.SaveChangesAsync();
        var recipient = Manager(context);
        var owner = Manager(context, 1);
        var pending = (await recipient.GetInvitationAsync(invitation.Id)).Data;
        Assert.Equal(task.Title, pending.TaskTitle);
        Assert.Equal(invitation.Message, pending.Message);
        Assert.True(pending.CanAccept);

        switch (historicalStatus)
        {
            case "Cancelled":
                Assert.True((await owner.CancelInvitationAsync(invitation.Id, task.Version)).Success);
                break;
            case "Accepted":
                Assert.True((await recipient.AcceptTaskInvitationAsync(invitation.Id)).Success);
                Assert.Equal(task.Id, (await recipient.GetInvitationAsync(invitation.Id)).Data.TaskRequestId);
                Assert.True((await owner.RemoveParticipantAsync(task.Id, 2, task.Version)).Success);
                break;
            case "Rejected":
                Assert.True((await recipient.RejectTaskInvitationAsync(invitation.Id)).Success);
                break;
            case "Expired":
                invitation.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
                break;
        }

        task.Title = "Confidential updated name";
        task.Description = "Confidential updated description";
        await context.SaveChangesAsync();
        var result = await recipient.GetInvitationAsync(invitation.Id);
        Assert.True(result.Success);
        Assert.Equal(historicalStatus, result.Data.Status);
        Assert.Null(result.Data.TaskTitle);
        Assert.Null(result.Data.TaskRequestId);
        Assert.Null(result.Data.InviterUserName);
        Assert.Null(result.Data.Message);
        Assert.False(result.Data.CanAccept);
        Assert.False(result.Data.CanReject);
    }

    [Fact]
    public async Task Legacy_manage_can_be_accepted_but_does_not_grant_owner_controls()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        await Seed(context, permission: TaskPermission.Manage);
        Assert.True((await Manager(context, 2).AcceptTaskInvitationAsync(1)).Success);
        var task = await context.TaskRequests.SingleAsync();
        var dal = new EfTaskRequestDal(context);
        Assert.True(await dal.CanEditAsync(task.Id, 2));
        Assert.False(await dal.CanManageAsync(task.Id, 2));
        Assert.False((await Manager(context, 2).InviteUserToTask(new()
            { TaskRequestId = task.Id, Username = "user3", Permission = TaskPermission.Edit })).Success);
        Assert.False((await Manager(context, 2).UpdateParticipantPermissionAsync(task.Id, 2, new()
            { Permission = TaskPermission.Edit, Version = task.Version })).Success);
        Assert.False((await Manager(context, 2).RemoveParticipantAsync(task.Id, 2, task.Version)).Success);
        Assert.Equal(TaskPermission.Manage, (await context.TaskShares.SingleAsync()).Permission);
    }

    [Fact]
    public async Task New_manage_grants_are_rejected_and_view_or_edit_updates_remain_available()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        await Seed(context, permission: TaskPermission.View);
        Assert.True((await Manager(context, 2).AcceptTaskInvitationAsync(1)).Success);
        var task = await context.TaskRequests.SingleAsync();
        var owner = Manager(context, 1);
        Assert.False((await owner.InviteUserToTask(new()
            { TaskRequestId = task.Id, Username = "user3", Permission = TaskPermission.Manage })).Success);
        Assert.False((await owner.UpdateParticipantPermissionAsync(task.Id, 2, new()
            { Permission = TaskPermission.Manage, Version = task.Version })).Success);
        Assert.False(await new EfTaskRequestDal(context).CanEditAsync(task.Id, 2));
        Assert.True(await TaskCollaborationTestServices.Create(context).CanAccessAsync(task.Id, 2));
        Assert.True((await owner.UpdateParticipantPermissionAsync(task.Id, 2, new()
            { Permission = TaskPermission.Edit, Version = task.Version })).Success);
        Assert.True(await new EfTaskRequestDal(context).CanEditAsync(task.Id, 2));
        Assert.Equal(TaskPermission.Edit, (await context.TaskShares.SingleAsync()).Permission);
    }

    [Fact]
    public async Task Expired_invitation_is_not_actionable_and_does_not_block_reinvitation()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        await Seed(context, expired: true);
        var recipient = Manager(context);
        Assert.Empty((await recipient.GetMyPendingInvitationsAsync()).Data);
        Assert.Equal("Expired", (await recipient.GetInvitationAsync(1)).Data.Status);
        Assert.False((await recipient.AcceptTaskInvitationAsync(1)).Success);
        Assert.False((await recipient.RejectTaskInvitationAsync(1)).Success);
        Assert.False((await Manager(context, 1).CancelInvitationAsync(1, 0)).Success);
        Assert.True((await Manager(context, 1).InviteUserToTask(new() { TaskRequestId = 1, Username = "  UsEr2  ", Permission = TaskPermission.Edit })).Success);
        Assert.Single((await recipient.GetMyPendingInvitationsAsync()).Data);
        Assert.Equal(TaskShareInvitationStatus.Pending, (await context.TaskShareInvitations.FindAsync(1))!.Status);
        Assert.Null((await context.TaskShareInvitations.FindAsync(1))!.RespondedAt);
    }

    [Fact]
    public async Task Workspace_owner_cannot_read_legacy_direct_invitation_history()
    {
        using var db = new TestDatabase();
        using var context = db.CreateContext();
        await Seed(context);
        var task = await context.TaskRequests.SingleAsync();
        task.Workspace = new Workspace { Name = "Legacy workspace" };
        await context.SaveChangesAsync();

        Assert.False((await Manager(context, 1).GetOutgoingInvitationsAsync(task.Id)).Success);
    }

    [Fact]
    public async Task Outgoing_history_only_expires_unanswered_invitations()
    {
        using var db = new TestDatabase();
        using var context = db.CreateContext();
        await Seed(context, expired: true);
        var invitation = await context.TaskShareInvitations.SingleAsync();
        var owner = Manager(context, 1);
        Assert.Equal("Expired", Assert.Single((await owner.GetOutgoingInvitationsAsync(1)).Data).Status);
        foreach (var decision in new[] { TaskShareInvitationStatus.Accepted, TaskShareInvitationStatus.Rejected,
                     TaskShareInvitationStatus.Cancelled })
        {
            invitation.Status = decision;
            invitation.RespondedAt = invitation.ExpiresAt!.Value.AddMinutes(-1);
            await context.SaveChangesAsync();
            var item = Assert.Single((await owner.GetOutgoingInvitationsAsync(1)).Data);
            Assert.Equal(decision.ToString(), item.Status);
            Assert.False(item.CanCancel);
        }
    }

    [Fact]
    public async Task Acceptance_persists_membership_response_and_access_and_retry_is_idempotent()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        await Seed(context);
        var access = TaskCollaborationTestServices.TaskRequests(context);
        Assert.False((await access.GetTaskById(1, 2)).Success);
        Assert.False((await Manager(context).GetParticipantsAsync(1)).Success);
        Assert.True((await Manager(context).AcceptTaskInvitationAsync(1)).Success);
        using var fresh = db.CreateContext();
        var recipient = Manager(fresh);
        var invitation = await fresh.TaskShareInvitations.SingleAsync();
        var respondedAt = invitation.RespondedAt;
        Assert.NotNull(respondedAt);
        Assert.Equal(TaskShareInvitationStatus.Accepted, invitation.Status);
        Assert.True((await recipient.AcceptTaskInvitationAsync(1)).Success);
        Assert.False((await recipient.RejectTaskInvitationAsync(1)).Success);
        Assert.Equal(respondedAt, invitation.RespondedAt);
        var share = Assert.Single(await fresh.TaskShares.ToListAsync());
        Assert.Equal(TaskPermission.Edit, share.Permission);
        Assert.NotNull(share.SharedAt);
        Assert.Empty((await recipient.GetMyPendingInvitationsAsync()).Data);
        Assert.Equal("Edit", Assert.Single((await recipient.GetMySharedTasksAsync()).Data).Permission);
        var task = await TaskCollaborationTestServices.TaskRequests(fresh).GetTaskById(1, 2);
        Assert.True(task.Success); Assert.True(task.Data.CanEdit); Assert.True(task.Data.CanViewParticipants);
        Assert.Equal(2, Assert.Single((await recipient.GetParticipantsAsync(1)).Data).UserId);
        Assert.Equal("Edit", Assert.Single((await Manager(fresh, 1).GetParticipantsAsync(1)).Data).Permission);
        Assert.Equal(TaskActivityType.InvitationAccepted, (await fresh.TaskActivities.SingleAsync()).ActivityType);
    }

    [Fact]
    public async Task Invitation_note_and_private_recipient_reply_are_trimmed_persisted_and_visible_to_sender()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        context.TaskRequests.Add(TestDatabase.Task()); await context.SaveChangesAsync();
        Assert.True((await Manager(context, 1).InviteUserToTask(new()
        { TaskRequestId = 1, Username = "user2", Permission = TaskPermission.View, Message = "  Please review this.  " })).Success);
        var recipient = Manager(context, 2);
        var detail = (await recipient.GetInvitationAsync(1)).Data;
        Assert.Equal("Please review this.", detail.Message);
        Assert.True((await recipient.RespondToInvitationAsync(1, true, "  I can review tomorrow.  ")).Success);
        using var fresh = db.CreateContext();
        var invitation = await fresh.TaskShareInvitations.SingleAsync();
        Assert.Equal("I can review tomorrow.", invitation.ResponseMessage);
        var outgoing = Assert.Single((await Manager(fresh, 1).GetOutgoingInvitationsAsync(1)).Data);
        Assert.Equal("Accepted", outgoing.Status);
        Assert.Equal("Please review this.", outgoing.Message);
        Assert.Equal("I can review tomorrow.", outgoing.ResponseMessage);
        Assert.False((await Manager(fresh, 3).GetInvitationAsync(1)).Success);
    }

    [Fact]
    public async Task Invitation_and_response_messages_enforce_server_length_limits()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        context.TaskRequests.Add(TestDatabase.Task()); await context.SaveChangesAsync();
        Assert.False((await Manager(context, 1).InviteUserToTask(new()
        { TaskRequestId = 1, Username = "user2", Permission = TaskPermission.View, Message = new string('x', 1001) })).Success);
        context.TaskShareInvitations.Add(new TaskShareInvitation { Id = 1, TaskRequestId = 1,
            InvitedByUserId = 1, InvitedUserId = 2, Permission = TaskPermission.View,
            ExpiresAt = DateTime.UtcNow.AddDays(1) });
        await context.SaveChangesAsync();
        Assert.False((await Manager(context, 2).RespondToInvitationAsync(1, true, new string('x', 1001))).Success);
        Assert.Equal(TaskShareInvitationStatus.Pending, (await context.TaskShareInvitations.FindAsync(1))!.Status);
    }

    [Fact]
    public async Task Rejection_persists_response_without_membership_and_retry_is_idempotent()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext(); await Seed(context);
        Assert.True((await Manager(context).RejectTaskInvitationAsync(1)).Success);
        using var fresh = db.CreateContext(); var manager = Manager(fresh);
        var invitation = await fresh.TaskShareInvitations.SingleAsync();
        Assert.Equal(TaskShareInvitationStatus.Rejected, invitation.Status);
        Assert.NotNull(invitation.RespondedAt);
        var timestamp = invitation.RespondedAt;
        Assert.True((await manager.RejectTaskInvitationAsync(1)).Success);
        Assert.False((await manager.AcceptTaskInvitationAsync(1)).Success);
        Assert.Equal(timestamp, invitation.RespondedAt);
        Assert.Empty(await fresh.TaskShares.ToListAsync());
        Assert.Empty((await manager.GetMyPendingInvitationsAsync()).Data);
        Assert.False(await new EfTaskShareDal(fresh).HasPermissionAsync(1, 2, TaskPermission.View));
        Assert.Equal(TaskActivityType.InvitationRejected, (await fresh.TaskActivities.SingleAsync()).ActivityType);
    }

    [Theory]
    [InlineData(0, null)] [InlineData(1, "View")] [InlineData(2, "Edit")] [InlineData(3, "Manage")] [InlineData(99, null)]
    public async Task Permission_contract_uses_names_and_invalid_history_is_not_normalized(int value, string? expected)
    {
        using var db = new TestDatabase(); using var context = db.CreateContext(); await Seed(context, permission: (TaskPermission)value);
        var manager = Manager(context);
        var dto = Assert.Single((await manager.GetMyPendingInvitationsAsync()).Data);
        Assert.Equal(expected, dto.Permission);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(expected, json.RootElement.GetProperty("permission").GetString());
        Assert.Equal(expected is not null, dto.CanAccept);
        Assert.Equal(expected is not null, (await manager.AcceptTaskInvitationAsync(1)).Success);
        if (expected is null)
        {
            Assert.Empty(await context.TaskShares.ToListAsync());
            Assert.Equal((TaskPermission)value, (await context.TaskShareInvitations.SingleAsync()).Permission);
            Assert.True((await manager.RejectTaskInvitationAsync(1)).Success);
        }
    }

    [Fact]
    public async Task Participants_excludes_pending_invitees_and_denies_unrelated_users()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext(); await Seed(context);
        Assert.Empty((await Manager(context, 1).GetParticipantsAsync(1)).Data);
        Assert.False((await Manager(context, 3).GetParticipantsAsync(1)).Success);
        Assert.False((await Manager(context, 3).GetInvitationAsync(1)).Success);
        Assert.False((await Manager(context, 3).AcceptTaskInvitationAsync(1)).Success);
        Assert.False((await Manager(context, 3).RejectTaskInvitationAsync(1)).Success);
        Assert.True((await Manager(context).AcceptTaskInvitationAsync(1)).Success);
        context.TaskShareInvitations.Add(new() { TaskRequestId = 1, InvitedByUserId = 1, InvitedUserId = 3, Permission = TaskPermission.View });
        await context.SaveChangesAsync();
        Assert.Equal(2, Assert.Single((await Manager(context, 1).GetParticipantsAsync(1)).Data).UserId);
        Assert.False((await Manager(context, 3).GetParticipantsAsync(1)).Success);
    }

    [Theory]
    [InlineData(false, TaskStatus.Pending)] [InlineData(true, TaskStatus.Completed)] [InlineData(true, TaskStatus.Cancelled)]
    public async Task Inactive_and_terminal_tasks_cannot_receive_invitations_or_new_members(bool active, TaskStatus status)
    {
        using var db = new TestDatabase(); using var context = db.CreateContext(); await Seed(context);
        var task = await context.TaskRequests.SingleAsync(); task.Activity = active; task.Status = status;
        await context.SaveChangesAsync();
        Assert.False((await Manager(context).AcceptTaskInvitationAsync(1)).Success);
        Assert.Empty((await Manager(context).GetMyPendingInvitationsAsync()).Data);
        Assert.False((await Manager(context, 1).InviteUserToTask(new() { TaskRequestId = 1, Username = "user3", Permission = TaskPermission.Edit })).Success);
        Assert.Empty(await context.TaskShares.ToListAsync());
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Competing_response_cannot_overwrite_a_committed_decision(bool firstAccepts)
    {
        using var db = new TestDatabase(); using var first = db.CreateContext(); await Seed(first);
        using var second = db.CreateContext();
        await second.TaskRequests.FindAsync(1); await second.TaskShareInvitations.FindAsync(1);
        var winner = Manager(first); var loser = Manager(second);
        Assert.True((await (firstAccepts ? winner.AcceptTaskInvitationAsync(1) : winner.RejectTaskInvitationAsync(1))).Success);
        Assert.False((await (firstAccepts ? loser.RejectTaskInvitationAsync(1) : loser.AcceptTaskInvitationAsync(1))).Success);
        using var fresh = db.CreateContext();
        Assert.Equal(firstAccepts ? TaskShareInvitationStatus.Accepted : TaskShareInvitationStatus.Rejected,
            (await fresh.TaskShareInvitations.SingleAsync()).Status);
        Assert.Equal(firstAccepts ? 1 : 0, await fresh.TaskShares.CountAsync());
    }

    [Fact]
    public async Task Realtime_failure_does_not_fail_persisted_invitation_or_notification()
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        context.TaskRequests.Add(TestDatabase.Task()); await context.SaveChangesAsync();
        var result = await Manager(context, 1, failRealtime: true).InviteUserToTask(new()
        { TaskRequestId = 1, Username = "user2", Permission = TaskPermission.Edit });
        Assert.True(result.Success);
        using var fresh = db.CreateContext();
        Assert.Single(await fresh.TaskShareInvitations.ToListAsync());
        Assert.Single(await fresh.Notifications.ToListAsync());
    }

    [Theory]
    [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, true)]
    public async Task Response_committed_during_competing_save_rolls_back_losing_response(bool winnerAccepts, bool loserAccepts)
    {
        using var db = new TestDatabase(); using var winnerContext = db.CreateContext(); await Seed(winnerContext);
        var barrier = new BeforeSave(); using var loserContext = db.CreateContext(barrier);
        barrier.Action = async () => Assert.True((await (winnerAccepts
            ? Manager(winnerContext).AcceptTaskInvitationAsync(1) : Manager(winnerContext).RejectTaskInvitationAsync(1))).Success);
        var loser = Manager(loserContext);
        Assert.False((await (loserAccepts ? loser.AcceptTaskInvitationAsync(1) : loser.RejectTaskInvitationAsync(1))).Success);
        using var fresh = db.CreateContext();
        Assert.Equal(winnerAccepts ? TaskShareInvitationStatus.Accepted : TaskShareInvitationStatus.Rejected,
            (await fresh.TaskShareInvitations.SingleAsync()).Status);
        Assert.Equal(winnerAccepts ? 1 : 0, await fresh.TaskShares.CountAsync());
    }

    [Fact]
    public async Task Concurrent_invitations_create_only_one_pending_record()
    {
        using var db = new TestDatabase(); using var winner = db.CreateContext();
        winner.TaskRequests.Add(TestDatabase.Task()); await winner.SaveChangesAsync();
        var barrier = new BeforeSave(); using var loser = db.CreateContext(barrier);
        var dto = new InviteUserToTaskDto { TaskRequestId = 1, Username = "user2", Permission = TaskPermission.Edit };
        barrier.Action = async () => Assert.True((await Manager(winner, 1).InviteUserToTask(dto)).Success);
        Assert.False((await Manager(loser, 1).InviteUserToTask(dto)).Success);
        using var fresh = db.CreateContext(); Assert.Single(await fresh.TaskShareInvitations.ToListAsync());
    }

    [Theory]
    [InlineData(0)] [InlineData(99)]
    public async Task Invalid_historical_membership_does_not_grant_access(int value)
    {
        using var db = new TestDatabase(); using var context = db.CreateContext();
        context.TaskRequests.Add(TestDatabase.Task());
        context.TaskShares.Add(new() { TaskRequestId = 1, SharedWithUserId = 2, Permission = (TaskPermission)value });
        await context.SaveChangesAsync();
        var tasks = TaskCollaborationTestServices.TaskRequests(context);
        Assert.False((await tasks.GetTaskById(1, 2)).Success);
        Assert.Empty((await tasks.GetTasksByUserId(2)).Data);
        Assert.False((await Manager(context).GetParticipantsAsync(1)).Success);
        Assert.Null(Assert.Single((await Manager(context, 1).GetParticipantsAsync(1)).Data).Permission);
        Assert.Empty((await Manager(context).GetMySharedTasksAsync()).Data);
    }

    [Fact]
    public void TaskShareController_allows_both_User_and_Admin_roles_on_invitation_and_sharing_endpoints()
    {
        var controller = typeof(TaskTracker.API.Controllers.TaskShareController);
        var methods = new[]
        {
            nameof(TaskTracker.API.Controllers.TaskShareController.InviteUserToTask),
            nameof(TaskTracker.API.Controllers.TaskShareController.AcceptTaskInvitation),
            nameof(TaskTracker.API.Controllers.TaskShareController.RejectTaskInvitation),
            nameof(TaskTracker.API.Controllers.TaskShareController.RespondToInvitation),
            nameof(TaskTracker.API.Controllers.TaskShareController.GetMyPendingInvitationsAsync),
            nameof(TaskTracker.API.Controllers.TaskShareController.GetInvitation),
            nameof(TaskTracker.API.Controllers.TaskShareController.GetParticipants),
            nameof(TaskTracker.API.Controllers.TaskShareController.GetMySharedTasksAsync),
            nameof(TaskTracker.API.Controllers.TaskShareController.GetSharedTaskDetailsAsync),
            nameof(TaskTracker.API.Controllers.TaskShareController.GetOutgoingInvitations),
            nameof(TaskTracker.API.Controllers.TaskShareController.CancelInvitation),
            nameof(TaskTracker.API.Controllers.TaskShareController.UpdatePermission),
            nameof(TaskTracker.API.Controllers.TaskShareController.RemoveParticipant)
        };

        foreach (var methodName in methods)
        {
            var method = controller.GetMethod(methodName);
            Assert.NotNull(method);
            var attr = Assert.IsType<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(
                Attribute.GetCustomAttribute(method!, typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute)));
            var roles = (attr.Roles ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("User", roles);
            Assert.Contains("Admin", roles);
        }
    }

    [Fact]
    public async Task Recipient_can_view_invitation_before_acceptance_and_unrelated_users_are_blocked()
    {
        using var db = new TestDatabase();
        using var context = db.CreateContext();
        context.TaskRequests.Add(TestDatabase.Task());
        await context.SaveChangesAsync();

        // Owner (1) invites recipient (2)
        var inviteResult = await Manager(context, 1).InviteUserToTask(new()
        {
            TaskRequestId = 1,
            Username = "user2",
            Permission = TaskPermission.Edit
        });
        Assert.True(inviteResult.Success);

        var invitation = await context.TaskShareInvitations.SingleAsync();
        var outbox = await context.BusinessOutboxMessages.SingleAsync();
        Assert.Equal(invitation.Id, outbox.InvitationId);
        Assert.Equal(InvitationEmailDeliveryStatus.Pending, outbox.DeliveryStatus);

        // Recipient (2) can view invitation details BEFORE accepting (no existing task membership required)
        var recipientDetail = await Manager(context, 2).GetInvitationAsync(invitation.Id);
        Assert.True(recipientDetail.Success);
        Assert.Equal(invitation.Id, recipientDetail.Data.Id);
        Assert.Equal(1, recipientDetail.Data.TaskRequestId);
        Assert.True(recipientDetail.Data.CanAccept);

        // Unrelated user (3) cannot view or respond to the invitation
        var unrelatedDetail = await Manager(context, 3).GetInvitationAsync(invitation.Id);
        Assert.False(unrelatedDetail.Success);
        var unrelatedRespond = await Manager(context, 3).RespondToInvitationAsync(invitation.Id, true, null);
        Assert.False(unrelatedRespond.Success);

        // Recipient (2) accepts and gains task access
        var acceptResult = await Manager(context, 2).RespondToInvitationAsync(invitation.Id, true, null);
        Assert.True(acceptResult.Success);
        var taskResult = await TaskCollaborationTestServices.TaskRequests(context).GetTaskById(1, 2);
        Assert.True(taskResult.Success);
    }
}
