using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;

namespace TaskTracker.Tests;

public class SubTaskPlanningHistoryTests
{
    [Fact]
    public async Task Create_and_edits_preserve_each_plan_for_point_in_time_queries()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        await SeedPersonalAsync(context);
        var service = TaskCollaborationTestServices.SubTasks(context);
        var dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        var created = Data(await service.CreateAsync(1, Details("  Planned work  ") with
        {
            Priority = TaskPriority.Low, DueDate = dueDate, AssigneeUserId = 2, UtcOffsetMinutes = 180
        }, 1));
        Assert.Empty(await context.SubTaskPlanningRevisions.ToListAsync());

        var first = Data(await service.UpdateAsync(1, created.Id, Edit(created) with { DueDate = dueDate.AddDays(3) }, 1));
        var second = Data(await service.UpdateAsync(1, created.Id, Edit(first) with { DueDate = null }, 1));
        var third = Data(await service.UpdateAsync(1, created.Id, Edit(second) with { Priority = TaskPriority.High }, 1));
        var fourth = Data(await service.UpdateAsync(1, created.Id, Edit(third) with
        {
            Title = "Renamed work", Description = "Updated plan"
        }, 1));

        await using var verify = database.CreateContext();
        var snapshot = await verify.SubTaskPlanningSnapshots.AsNoTracking().SingleAsync();
        Assert.Equal((created.Id, 1, 1), (snapshot.SubTaskId, snapshot.TaskRequestId, snapshot.CreatedByUserId));
        Assert.Equal(created.CreatedAt, snapshot.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, snapshot.CreatedAtUtc.Kind);
        Assert.Equal(180, snapshot.InitialUtcOffsetMinutes);
        Assert.Equal(new SubTaskPlan
        {
            Title = "Planned work", Description = "Subtask description", Priority = TaskPriority.Low,
            DueDate = dueDate, AssigneeUserId = 2
        }, snapshot.InitialPlan);

        var revisions = await verify.SubTaskPlanningRevisions.AsNoTracking().OrderBy(x => x.SubTaskVersion).ToListAsync();
        Assert.Equal([first.Version, second.Version, third.Version, fourth.Version], revisions.Select(x => x.SubTaskVersion));
        Assert.All(revisions, revision =>
        {
            Assert.Equal((created.Id, 1, 1), (revision.SubTaskId, revision.TaskRequestId, revision.ChangedByUserId));
            Assert.Equal(DateTimeKind.Utc, revision.ChangedAtUtc.Kind);
        });
        Assert.Equal(snapshot.InitialPlan, revisions[0].Before);
        Assert.Equal(revisions[0].Before with { DueDate = dueDate.AddDays(3) }, revisions[0].After);
        Assert.Equal(revisions[0].After, revisions[1].Before);
        Assert.Equal(revisions[1].Before with { DueDate = null }, revisions[1].After);
        Assert.Equal(revisions[1].After, revisions[2].Before);
        Assert.Equal(revisions[2].Before with { Priority = TaskPriority.High }, revisions[2].After);
        Assert.Equal(revisions[2].After, revisions[3].Before);
        Assert.Equal(SubTaskPlan.Capture(await verify.SubTasks.SingleAsync()), revisions[3].After);

        async Task<SubTaskPlan?> PlanAt(DateTime utc) =>
            (await verify.SubTaskPlanningRevisions.AsNoTracking()
                .Where(x => x.SubTaskId == created.Id && x.ChangedAtUtc <= utc)
                .OrderByDescending(x => x.ChangedAtUtc).ThenByDescending(x => x.SubTaskVersion)
                .FirstOrDefaultAsync())?.After ?? (snapshot.CreatedAtUtc <= utc ? snapshot.InitialPlan : null);

        Assert.Null(await PlanAt(snapshot.CreatedAtUtc.AddTicks(-1)));
        Assert.Equal(snapshot.InitialPlan, await PlanAt(snapshot.CreatedAtUtc));
        foreach (var revision in revisions)
        {
            Assert.Equal(revision.Before, await PlanAt(revision.ChangedAtUtc.AddTicks(-1)));
            Assert.Equal(revision.After, await PlanAt(revision.ChangedAtUtc));
        }
    }

    [Fact]
    public async Task No_op_details_and_assignment_keep_the_version_and_history()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        await SeedPersonalAsync(context);
        var service = TaskCollaborationTestServices.SubTasks(context);
        var created = Data(await service.CreateAsync(1, Details() with { AssigneeUserId = 2 }, 1));
        var unchanged = Data(await service.UpdateAsync(1, created.Id, Edit(created) with
        {
            Title = " " + created.Title, Description = created.Description + " ", UtcOffsetMinutes = 180
        }, 1));
        Assert.Equal(created.Version, unchanged.Version);
        unchanged = Data(await service.AssignAsync(1, created.Id, new()
        {
            Version = created.Version, AssigneeUserId = 2
        }, 1));
        Assert.Equal(created.Version, unchanged.Version);
        Assert.Empty(await context.SubTaskPlanningRevisions.ToListAsync());
        Assert.Equal(1, await context.SubTaskPlanningSnapshots.CountAsync());
        Assert.Equal(2, await context.SubTaskActivities.CountAsync());

        var started = Data(await service.StartAsync(1, created.Id, Version(created.Version), 2));
        var unassigned = Data(await service.UnassignAsync(1, created.Id, Version(started.Version) with { RemovalReason = "Work returned to owner" }, 1));
        var revision = await context.SubTaskPlanningRevisions.AsNoTracking().SingleAsync();
        Assert.Equal(started.Version + 1, unassigned.Version);
        Assert.Equal(unassigned.Version, revision.SubTaskVersion);
        Assert.Equal(2, revision.Before.AssigneeUserId);
        Assert.Equal(revision.Before with { AssigneeUserId = null }, revision.After);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failed_commit_rolls_back_plan_activity_and_subtask_and_allows_retry(bool creating)
    {
        using var database = new TestDatabase();
        var fail = new FailCommit();
        await using var context = database.CreateContext(fail);
        await SeedPersonalAsync(context);
        var service = TaskCollaborationTestServices.SubTasks(context);
        var existing = creating ? null : Data(await service.CreateAsync(1, Details(), 1));
        Task<IDataResult<SubTaskDto>> Write() => existing is null
            ? service.CreateAsync(1, Details("New plan"), 1)
            : service.UpdateAsync(1, existing.Id, Edit(existing) with { Title = "New plan" }, 1);

        fail.Armed = true;
        await Assert.ThrowsAsync<InvalidOperationException>(Write);
        await using var verify = database.CreateContext();
        var persisted = await verify.SubTasks.AsNoTracking().SingleOrDefaultAsync();
        Assert.Equal(existing?.Title, persisted?.Title);
        Assert.Equal(existing?.Version, persisted?.Version);
        Assert.Equal(creating ? 0 : 1, await verify.SubTaskPlanningSnapshots.CountAsync());
        Assert.Empty(await verify.SubTaskPlanningRevisions.ToListAsync());
        Assert.Equal(creating ? 0 : 1, await verify.SubTaskActivities.CountAsync());

        var retried = Data(await Write());
        Assert.Equal("New plan", retried.Title);
        Assert.Equal(1, await verify.SubTasks.CountAsync());
        Assert.Equal(1, await verify.SubTaskPlanningSnapshots.CountAsync());
        Assert.Equal(creating ? 0 : 1, await verify.SubTaskPlanningRevisions.CountAsync());
        Assert.Equal(creating ? 1 : 2, await verify.SubTaskActivities.CountAsync());
    }

    [Fact]
    public async Task Tracked_history_rejects_modification_and_deletion()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        await SeedPersonalAsync(context);
        var service = TaskCollaborationTestServices.SubTasks(context);
        var created = Data(await service.CreateAsync(1, Details(), 1));
        Data(await service.UpdateAsync(1, created.Id, Edit(created) with { Priority = TaskPriority.High }, 1));

        var revision = await context.SubTaskPlanningRevisions.SingleAsync();
        context.Entry(revision).ComplexProperty(x => x.After).Property(x => x.Priority).CurrentValue = TaskPriority.Low;
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.SubTaskPlanningSnapshots.Remove(await context.SubTaskPlanningSnapshots.SingleAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
    }

    internal static UpdateSubTaskDto Edit(SubTaskDto item) => new()
    {
        Version = item.Version, Title = item.Title, Description = item.Description,
        Priority = item.Priority, DueDate = item.DueDate
    };

    private sealed class FailCommit : DbTransactionInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new InvalidOperationException("Injected failure before transaction commit.");
            }
            return ValueTask.FromResult(result);
        }
    }
}
