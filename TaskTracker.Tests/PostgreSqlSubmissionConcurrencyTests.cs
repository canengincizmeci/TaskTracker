using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Tests;

public class PostgreSqlSubmissionConcurrencyTests
{
    private static async Task SeedDelegated(PostgreSqlTestDatabase database, TaskStatus status)
    {
        await using var context = database.CreateContext();
        var task = TestDatabase.Task(); task.AssigneeUserId = 2; task.Status = status;
        context.TaskRequests.Add(task);
        context.TaskShares.AddRange(
            new TaskShare { TaskRequestId = 1, SharedWithUserId = 2, Permission = TaskPermission.Edit },
            new TaskShare { TaskRequestId = 1, SharedWithUserId = 3, Permission = TaskPermission.Edit });
        await context.SaveChangesAsync();
    }

    [PostgreSqlFact]
    public async Task Parallel_submissions_have_one_atomic_winner()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await SeedDelegated(database, TaskStatus.InProgress);
        var barrier = new SaveBarrierInterceptor("max(");
        await using var firstContext = database.CreateContext(barrier);
        await using var secondContext = database.CreateContext(barrier);

        var results = await Task.WhenAll(
            TaskCollaborationTestServices.TaskRequests(firstContext).SubmitAsync(1, new() { Version = 0, Content = "First" }, 2),
            TaskCollaborationTestServices.TaskRequests(secondContext).SubmitAsync(1, new() { Version = 0, Content = "Second" }, 2));

        Assert.Single(results, x => x.Success);
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, x => !x.Success));
        await using var verify = database.CreateContext();
        Assert.Equal(TaskStatus.InReview, (await verify.TaskRequests.SingleAsync()).Status);
        Assert.Single(await verify.TaskSubmissions.ToListAsync());
        Assert.Single(await verify.TaskActivities.Where(x => x.ActivityType == TaskActivityType.SubmissionCreated).ToListAsync());
    }

    [PostgreSqlFact]
    public async Task Competing_review_decisions_have_one_atomic_winner()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await SeedDelegated(database, TaskStatus.InReview);
        await using (var seed = database.CreateContext())
        {
            seed.TaskSubmissions.Add(new TaskSubmission
            { TaskRequestId = 1, SubmittedByUserId = 2, RevisionNumber = 1, Content = "Work" });
            await seed.SaveChangesAsync();
        }
        var barrier = new SaveBarrierInterceptor("FOR NO KEY UPDATE");
        await using var approveContext = database.CreateContext(barrier);
        await using var changesContext = database.CreateContext(barrier);

        var results = await Task.WhenAll(
            TaskCollaborationTestServices.TaskRequests(approveContext).ReviewAsync(1, 1,
                new() { Version = 0, Decision = TaskReviewDecision.Approved }, 1),
            TaskCollaborationTestServices.TaskRequests(changesContext).ReviewAsync(1, 1,
                new() { Version = 0, Decision = TaskReviewDecision.ChangesRequested, Feedback = "Revise" }, 1));

        Assert.Single(results, x => x.Success);
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, x => !x.Success));
        await using var verify = database.CreateContext();
        var review = Assert.Single(await verify.TaskSubmissionReviews.ToListAsync());
        var task = await verify.TaskRequests.SingleAsync();
        Assert.Equal(review.Decision == TaskReviewDecision.Approved ? TaskStatus.Completed : TaskStatus.InProgress, task.Status);
        Assert.Single(await verify.TaskActivities.Where(x => x.ActivityType == TaskActivityType.SubmissionApproved ||
            x.ActivityType == TaskActivityType.ChangesRequested).ToListAsync());
    }

    [PostgreSqlFact]
    public async Task Competing_reopens_preserve_deliveries_and_start_only_one_new_cycle()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await SeedDelegated(database, TaskStatus.InProgress);
        await using (var seed = database.CreateContext())
        {
            var manager = TaskCollaborationTestServices.TaskRequests(seed);
            var submission = await manager.SubmitAsync(1, new() { Version = 0, Content = "First delivery" }, 2);
            Assert.True(submission.Success);
            Assert.True((await manager.ReviewAsync(1, submission.Data.Id,
                new() { Version = 1, Decision = TaskReviewDecision.Approved }, 1)).Success);
        }

        var barrier = new SaveBarrierInterceptor("FOR NO KEY UPDATE");
        await using var first = database.CreateContext(barrier);
        await using var second = database.CreateContext(barrier);
        var results = await Task.WhenAll(
            TaskCollaborationTestServices.TaskRequests(first).ReopenTaskAsync(1, new() { Version = 2, Reason = "Follow-up A" }, 1),
            TaskCollaborationTestServices.TaskRequests(second).ReopenTaskAsync(1, new() { Version = 2, Reason = "Follow-up B" }, 1));
        Assert.Single(results, x => x.Success);
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, x => !x.Success));

        await using var verify = database.CreateContext();
        var reopened = Assert.Single(await verify.TaskActivities.Include(x => x.ReopeningDetail)
            .Where(x => x.ActivityType == TaskActivityType.TaskReopened).ToListAsync());
        Assert.Equal(TaskStatus.Completed, reopened.FromStatus);
        Assert.NotNull(reopened.ReopeningDetail?.Reason);
        Assert.Equal(TaskStatus.Pending, (await verify.TaskRequests.SingleAsync()).Status);
        Assert.Single(await verify.TaskSubmissionReviews.ToListAsync());
        var managerAfterReopen = TaskCollaborationTestServices.TaskRequests(verify);
        Assert.True((await managerAfterReopen.StartTaskAsync(1, new() { Version = 3 }, 2)).Success);
        var secondSubmission = await managerAfterReopen.SubmitAsync(1, new() { Version = 4, Content = "Second delivery" }, 2);
        Assert.True(secondSubmission.Success);
        Assert.True((await managerAfterReopen.ReviewAsync(1, secondSubmission.Data.Id,
            new() { Version = 5, Decision = TaskReviewDecision.Approved }, 1)).Success);
        Assert.Equal(2, await verify.TaskSubmissionReviews.CountAsync());
        Assert.Equal(2, await verify.TaskActivities.CountAsync(x => x.ToStatus == TaskStatus.Completed));
    }

    [PostgreSqlFact]
    public async Task Review_and_cancellation_have_one_atomic_winner()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await SeedDelegated(database, TaskStatus.InReview);
        await using (var seed = database.CreateContext())
        {
            seed.TaskSubmissions.Add(new TaskSubmission
            { TaskRequestId = 1, SubmittedByUserId = 2, RevisionNumber = 1, Content = "Work" });
            await seed.SaveChangesAsync();
        }
        var barrier = new SaveBarrierInterceptor("FROM \"TaskRequests\" AS");
        await using var reviewContext = database.CreateContext(barrier);
        await using var cancelContext = database.CreateContext(barrier);

        var reviewTask = TaskCollaborationTestServices.TaskRequests(reviewContext).ReviewAsync(1, 1,
            new() { Version = 0, Decision = TaskReviewDecision.Approved }, 1);
        var cancelTask = TaskCollaborationTestServices.TaskRequests(cancelContext).CancelTaskAsync(1, new() { Version = 0 }, 1);
        await Task.WhenAll(reviewTask, cancelTask);

        var results = new IResult[] { reviewTask.Result, cancelTask.Result };
        Assert.Single(results, x => x.Success);
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, x => !x.Success));
        await using var verify = database.CreateContext();
        var task = await verify.TaskRequests.SingleAsync();
        Assert.Contains(task.Status, new[] { TaskStatus.Completed, TaskStatus.Cancelled });
        Assert.Equal(task.Status == TaskStatus.Completed ? 1 : 0, await verify.TaskSubmissionReviews.CountAsync());
        Assert.Single(await verify.TaskActivities.ToListAsync());
    }

    [PostgreSqlTheory]
    [InlineData("reassign")]
    [InlineData("remove")]
    [InlineData("downgrade")]
    public async Task Submission_and_responsibility_change_have_one_atomic_winner(string operation)
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await SeedDelegated(database, TaskStatus.InProgress);
        var isReassignment = operation == "reassign";
        var barrier = new SaveBarrierInterceptor("TaskActivities");
        var revocationGate = new PostgreSqlCommandGate("FROM \"SubTasks\" AS", pause: true);
        var revisionRead = new PostgreSqlCommandGate("max(", pause: false);
        await using var submitContext = database.CreateContext(isReassignment ? barrier : revisionRead);
        await using var responsibilityContext = database.CreateContext(isReassignment ? barrier : revocationGate);
        Task<IResult> responsibility = operation switch
        {
            "reassign" => TaskCollaborationTestServices.TaskRequests(responsibilityContext).AssignTaskAsync(1,
                new() { Version = 0, AssigneeUserId = 3 }, 1),
            "remove" => TaskCollaborationTestServices.TaskShares(responsibilityContext, 1)
                .RemoveParticipantAsync(1, 2, 0),
            _ => TaskCollaborationTestServices.TaskShares(responsibilityContext, 1)
                .UpdateParticipantPermissionAsync(1, 2, new() { Version = 0, Permission = TaskPermission.View })
        };
        Task<IDataResult<TaskSubmissionDto>> submit;
        try
        {
            // Let submission read the active permission while revocation holds the parent lock
            // and has yet to apply the permission change. The version check must reject the stale save.
            if (!isReassignment) await revocationGate.Arrived;
            submit = TaskCollaborationTestServices.TaskRequests(submitContext).SubmitAsync(1,
                new() { Version = 0, Content = "Concurrent work" }, 2);
            if (!isReassignment) await revisionRead.Arrived;
        }
        finally { revocationGate.Release(); }
        await Task.WhenAll(submit, responsibility);

        var results = new IResult[] { submit.Result, responsibility.Result };
        Assert.Single(results, x => x.Success);
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, x => !x.Success));
        await using var verify = database.CreateContext();
        var task = await verify.TaskRequests.SingleAsync();
        var submissions = await verify.TaskSubmissions.ToListAsync();
        if (task.Status == TaskStatus.InReview)
        {
            Assert.Single(submissions);
            Assert.Equal(2, task.AssigneeUserId);
            Assert.Equal(TaskPermission.Edit,
                (await verify.TaskShares.SingleAsync(x => x.SharedWithUserId == 2)).Permission);
        }
        else
        {
            Assert.Empty(submissions);
            Assert.Equal(TaskStatus.Pending, task.Status);
        }
    }

    [PostgreSqlFact]
    public async Task Stale_review_cannot_cross_cancel_reopen_and_new_submission()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await SeedDelegated(database, TaskStatus.InReview);
        await using (var seed = database.CreateContext())
        {
            seed.TaskSubmissions.Add(new TaskSubmission
            { TaskRequestId = 1, SubmittedByUserId = 2, RevisionNumber = 1, Content = "Old" });
            await seed.SaveChangesAsync();
        }
        await using var staleContext = database.CreateContext();
        await staleContext.TaskRequests.SingleAsync();
        await staleContext.TaskSubmissions.SingleAsync();
        await using (var current = database.CreateContext())
        {
            var manager = TaskCollaborationTestServices.TaskRequests(current);
            Assert.True((await manager.CancelTaskAsync(1, new() { Version = 0 }, 1)).Success);
            Assert.True((await manager.ReopenTaskAsync(1, new() { Version = 1 }, 1)).Success);
            Assert.True((await manager.StartTaskAsync(1, new() { Version = 2 }, 2)).Success);
            Assert.True((await manager.SubmitAsync(1, new() { Version = 3, Content = "New" }, 2)).Success);
        }

        var stale = await TaskCollaborationTestServices.TaskRequests(staleContext).ReviewAsync(1, 1,
            new() { Version = 0, Decision = TaskReviewDecision.Approved }, 1);
        Assert.IsAssignableFrom<IConflictResult>(stale);
        await using var verify = database.CreateContext();
        Assert.Empty(await verify.TaskSubmissionReviews.ToListAsync());
        Assert.Equal(TaskStatus.InReview, (await verify.TaskRequests.SingleAsync()).Status);
    }
}
