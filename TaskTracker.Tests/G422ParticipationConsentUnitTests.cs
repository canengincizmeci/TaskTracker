using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class G422ParticipationConsentUnitTests
{
    private const string Policy = SubTaskParticipationConsentEvent.CurrentPolicyVersion;

    [Fact]
    public async Task Working_access_epoch_lifecycle_tracks_edit_view_edit_removal_rejoin_and_deduplicates_identical_calls()
    {
        using var db = new TestDatabase();
        await using var context = db.CreateContext();

        Assert.True((await TaskRequests(context).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Epoch lifecycle", Description = "Track transitions", Category = "G422"
        }, 1)).Success);
        var task = await context.TaskRequests.SingleAsync();
        Assert.Single(await context.TaskWorkingAccessEpochs.Where(x => x.UserId == 1).ToListAsync());

        var invite1 = new TaskShareInvitation { TaskRequestId = task.Id, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
        context.TaskShareInvitations.Add(invite1);
        await context.SaveChangesAsync();
        Assert.True((await TaskShares(context, 2).RespondToInvitationAsync(invite1.Id, true, null)).Success);

        var version = (await context.TaskRequests.AsNoTracking().SingleAsync()).Version;
        Assert.True((await TaskShares(context, 1).UpdateParticipantPermissionAsync(task.Id, 2,
            new UpdateParticipantPermissionDto { Permission = TaskPermission.View, Version = version })).Success);
        // Duplicate identical View permission call must not create duplicate epoch.
        version = (await context.TaskRequests.AsNoTracking().SingleAsync()).Version;
        Assert.True((await TaskShares(context, 1).UpdateParticipantPermissionAsync(task.Id, 2,
            new UpdateParticipantPermissionDto { Permission = TaskPermission.View, Version = version })).Success);

        version = (await context.TaskRequests.AsNoTracking().SingleAsync()).Version;
        Assert.True((await TaskShares(context, 1).UpdateParticipantPermissionAsync(task.Id, 2,
            new UpdateParticipantPermissionDto { Permission = TaskPermission.Edit, Version = version })).Success);

        version = (await context.TaskRequests.AsNoTracking().SingleAsync()).Version;
        Assert.True((await TaskShares(context, 1).RemoveParticipantAsync(task.Id, 2, version)).Success);

        var invite2 = new TaskShareInvitation { TaskRequestId = task.Id, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
        context.TaskShareInvitations.Add(invite2);
        await context.SaveChangesAsync();
        Assert.True((await TaskShares(context, 2).RespondToInvitationAsync(invite2.Id, true, null)).Success);

        var user2Epochs = await context.TaskWorkingAccessEpochs
            .Where(x => x.TaskRequestId == task.Id && x.UserId == 2)
            .OrderBy(x => x.EpochSequence)
            .ToListAsync();
        Assert.Equal(5, user2Epochs.Count);
        Assert.Equal(
            [
                TaskWorkingAccessEpoch.InvitationAccepted,
                TaskWorkingAccessEpoch.PermissionDowngraded,
                TaskWorkingAccessEpoch.PermissionUpgraded,
                TaskWorkingAccessEpoch.ParticipantRemoved,
                TaskWorkingAccessEpoch.InvitationAccepted
            ],
            user2Epochs.Select(x => x.TransitionType));
        Assert.Null(user2Epochs[0].AccessEndedAtUtc);
        Assert.NotNull(user2Epochs[1].AccessEndedAtUtc);
        Assert.Null(user2Epochs[2].AccessEndedAtUtc);
        Assert.NotNull(user2Epochs[3].AccessEndedAtUtc);
        Assert.Null(user2Epochs[4].AccessEndedAtUtc);
    }

    [Fact]
    public async Task Only_assigned_participant_can_manage_own_consent_and_reassignment_or_reopen_starts_unconsented()
    {
        using var db = new TestDatabase();
        await using var context = db.CreateContext();

        Assert.True((await TaskRequests(context).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Participation unit", Description = "Self-only", Category = "G422"
        }, 1)).Success);
        var taskId = await context.TaskRequests.Select(x => x.Id).SingleAsync();
        var invite = new TaskShareInvitation { TaskRequestId = taskId, InvitedUserId = 2, InvitedByUserId = 1, Permission = TaskPermission.Edit };
        context.TaskShareInvitations.Add(invite);
        await context.SaveChangesAsync();
        Assert.True((await TaskShares(context, 2).RespondToInvitationAsync(invite.Id, true, null)).Success);

        var subTasks = SubTasks(context);
        var child = Data(await subTasks.CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Subtask 1", Description = "Consent scope", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));
        var period1 = await context.SubTaskAssignments.SingleAsync(x => x.SubTaskId == child.Id && x.UserId == 2);

        // Owner (1) and unrelated user (3) cannot grant on behalf of participant (2).
        Assert.False((await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = child.Version, AssignmentId = period1.Id, PolicyVersion = Policy }, 1)).Success);
        Assert.False((await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = child.Version, AssignmentId = period1.Id, PolicyVersion = Policy }, 3)).Success);

        // Policy mismatch returns 409 conflict.
        Assert.IsAssignableFrom<IConflictResult>(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = child.Version, PolicyVersion = "wrong" }, 2));

        // Participant 2 grants for period 1; replay produces no duplicate.
        var granted = Data(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = child.Version, PolicyVersion = Policy }, 2));
        Assert.True(granted.Granted);
        Assert.Equal(period1.Id, granted.AssignmentId);
        Assert.Equal(1, await context.SubTaskParticipationConsentEvents.CountAsync());

        var replayed = Data(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = granted.SubTaskVersion, PolicyVersion = Policy }, 2));
        Assert.True(replayed.Granted);
        Assert.Equal(1, await context.SubTaskParticipationConsentEvents.CountAsync());

        // Reassign (remove + re-add) creates period 2 which starts unconsented.
        Assert.True((await subTasks.SetAssignmentsAsync(taskId, child.Id,
            new SetSubTaskAssignmentsDto { Version = granted.SubTaskVersion, UserIds = [], RemovalReason = "Pause" }, 1)).Success);
        var afterRemove = Data(await subTasks.GetAsync(taskId, child.Id, 1));
        Assert.True((await subTasks.SetAssignmentsAsync(taskId, child.Id,
            new SetSubTaskAssignmentsDto { Version = afterRemove.Version, UserIds = [2] }, 1)).Success);
        var period2 = await context.SubTaskAssignments.SingleAsync(x => x.SubTaskId == child.Id && x.UserId == 2 && x.RemovedAtUtc == null);
        Assert.NotEqual(period1.Id, period2.Id);

        var statusAfterReassign = Data(await subTasks.GetParticipationConsentAsync(taskId, child.Id, 2));
        Assert.Equal(period2.Id, statusAfterReassign.AssignmentId);
        Assert.False(statusAfterReassign.Granted);

        // Grant on period 2, complete subtask, then reopen -> period 3 starts unconsented.
        var g2 = Data(await subTasks.UpdateParticipationConsentAsync(taskId, child.Id,
            new UpdateSubTaskParticipationConsentDto { Granted = true, Version = statusAfterReassign.SubTaskVersion, PolicyVersion = Policy }, 2));
        Assert.True(g2.Granted);
        Assert.True((await subTasks.StartAsync(taskId, child.Id, new SubTaskCommandDto { Version = g2.SubTaskVersion }, 2)).Success);
        var inProg = Data(await subTasks.GetAsync(taskId, child.Id, 2));
        var submitted = Data(await subTasks.SubmitAsync(taskId, child.Id,
            new CreateSubTaskSubmissionDto { Version = inProg.Version, Content = "Done" }, 2));
        Assert.True((await subTasks.ReviewAsync(taskId, child.Id, submitted.CurrentSubmissionId!.Value,
            new ReviewSubTaskSubmissionDto { Version = submitted.Version, Decision = TaskReviewDecision.Approved }, 1)).Success);
        var completed = Data(await subTasks.GetAsync(taskId, child.Id, 1));
        Assert.True((await subTasks.ReopenAsync(taskId, child.Id, new SubTaskCommandDto { Version = completed.Version }, 1)).Success);

        var period3Status = Data(await subTasks.GetParticipationConsentAsync(taskId, child.Id, 2));
        Assert.NotEqual(period2.Id, period3Status.AssignmentId);
        Assert.False(period3Status.Granted);
        // Prior period 1 & 2 events remain intact.
        Assert.Equal(2, await context.SubTaskParticipationConsentEvents.CountAsync());
    }
}
