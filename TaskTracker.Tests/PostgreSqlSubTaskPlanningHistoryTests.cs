using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using static TaskTracker.Tests.SubTaskPlanningHistoryTests;
using static TaskTracker.Tests.SubTaskWorkflowTests;

namespace TaskTracker.Tests;

public class PostgreSqlSubTaskPlanningHistoryTests
{
    [PostgreSqlFact]
    public async Task Concurrent_plan_edits_commit_only_the_winning_revision_and_can_retry_the_loser()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var seed = database.CreateContext();
        await SeedPersonalAsync(seed);
        var initial = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        var created = Data(await TaskCollaborationTestServices.SubTasks(seed).CreateAsync(1,
            Details() with { DueDate = initial }, 1));

        var barrier = new SaveBarrierInterceptor("INSERT INTO \"SubTaskPlanningRevisions\"");
        await using var first = database.CreateContext(barrier);
        await using var second = database.CreateContext(barrier);
        var results = await Task.WhenAll(
            TaskCollaborationTestServices.SubTasks(first).UpdateAsync(1, created.Id,
                Edit(created) with { DueDate = initial.AddDays(1) }, 1),
            TaskCollaborationTestServices.SubTasks(second).UpdateAsync(1, created.Id,
                Edit(created) with { DueDate = initial.AddDays(2) }, 1));
        var winner = Data(Assert.Single(results, x => x.Success));
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, x => !x.Success));

        await using var verify = database.CreateContext();
        var snapshot = await verify.SubTaskPlanningSnapshots.AsNoTracking().SingleAsync();
        var revision = await verify.SubTaskPlanningRevisions.AsNoTracking().SingleAsync();
        Assert.Equal(DateTimeKind.Utc, revision.ChangedAtUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, snapshot.CreatedAtUtc.Kind);
        Assert.Equal(snapshot.InitialPlan, revision.Before);
        Assert.Equal(initial, revision.Before.DueDate);
        Assert.Equal(winner.DueDate, revision.After.DueDate);
        Assert.Equal(created.Version + 1, winner.Version);
        Assert.Equal(winner.Version, revision.SubTaskVersion);
        Assert.Equal(revision.After, SubTaskPlan.Capture(await verify.SubTasks.AsNoTracking().SingleAsync()));
        Assert.Equal(1, await verify.SubTaskActivities.CountAsync(x => x.ActivityType == TaskActivityType.TaskDetailsUpdated));

        var losingService = TaskCollaborationTestServices.SubTasks(results[0].Success ? second : first);
        var retried = Data(await losingService.UpdateAsync(1, created.Id, Edit(winner) with { Priority = TaskPriority.High }, 1));
        var latest = await verify.SubTaskPlanningRevisions.AsNoTracking().SingleAsync(x => x.SubTaskVersion == retried.Version);
        Assert.Equal(revision.After, latest.Before);
        Assert.Equal(latest.Before with { Priority = TaskPriority.High }, latest.After);
        Assert.Equal(2, await verify.SubTaskPlanningRevisions.CountAsync());
        Assert.Equal(2, await verify.SubTaskActivities.CountAsync(x => x.ActivityType == TaskActivityType.TaskDetailsUpdated));
    }

    [PostgreSqlFact]
    public async Task Legacy_upgrade_has_no_backfill_and_first_edit_records_only_the_observed_transition()
    {
        const string previousMigration = "20261127190016_AddTaskMlConsent";
        await using var database = await PostgreSqlTestDatabase.CreateAsync(previousMigration);
        await using var context = database.CreateContext();
        await SeedPersonalAsync(context);
        var legacy = new SubTask
        {
            TaskRequestId = 1, CreatedByUserId = 1, Title = "Legacy", Description = "Current pre-migration plan",
            Priority = TaskPriority.Medium, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
            CreatedAt = DateTime.UtcNow.AddDays(-10)
        };
        context.SubTasks.Add(legacy);
        await context.SaveChangesAsync();
        // Seed the activity with columns available to the original schema.
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SubTaskActivities" ("SubTaskId", "TaskRequestId", "ActorUserId", "ActivityType", "CreatedAt")
            VALUES ({legacy.Id}, 1, 1, 'TaskCreated', {legacy.CreatedAt})
            """);
        legacy.Priority = TaskPriority.Low;
        await context.SaveChangesAsync();

        await context.Database.MigrateAsync();
        context.ChangeTracker.Clear();
        Assert.Empty(await context.SubTaskPlanningSnapshots.ToListAsync());
        Assert.Empty(await context.SubTaskPlanningRevisions.ToListAsync());
        Assert.Equal(1, await context.SubTaskActivities.CountAsync());
        Assert.Null((await context.SubTaskActivities.SingleAsync()).AssignmentId);
        var service = TaskCollaborationTestServices.SubTasks(context);
        var observed = Data(await service.GetAsync(1, legacy.Id, 1));
        Assert.Equal(legacy.DueDate, observed.DueDate);
        Assert.Equal(1, observed.Version);
        Assert.Equal(TaskPriority.Low, observed.Priority);
        Data(await service.UpdateAsync(1, legacy.Id, Edit(observed), 1));
        Assert.Empty(await context.SubTaskPlanningRevisions.ToListAsync());

        var changed = Data(await service.UpdateAsync(1, legacy.Id, Edit(observed) with { Priority = TaskPriority.High }, 1));
        var revision = await context.SubTaskPlanningRevisions.AsNoTracking().SingleAsync();
        Assert.Equal(changed.Version, revision.SubTaskVersion);
        Assert.Equal(SubTaskPlan.Capture(legacy), revision.Before);
        Assert.Equal(revision.Before with { Priority = TaskPriority.High }, revision.After);
        Assert.True(revision.ChangedAtUtc > legacy.CreatedAt);
        Assert.Empty(await context.SubTaskPlanningSnapshots.ToListAsync());

        await context.Database.MigrateAsync(previousMigration);
        Assert.Equal(TaskPriority.High, (await context.SubTasks.AsNoTracking().SingleAsync()).Priority);
        Assert.Equal(2, await context.SubTaskActivities.CountAsync());
        await context.Database.MigrateAsync();
        Assert.Empty(await context.SubTaskPlanningSnapshots.ToListAsync());
        Assert.Empty(await context.SubTaskPlanningRevisions.ToListAsync());
    }
}
