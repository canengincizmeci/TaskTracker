using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class PostgreSqlAnalyticsOutboxTests
{
    [PostgreSqlFact]
    public async Task Task_creation_and_edit_write_correlated_events_and_version_touches_write_none()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        await context.Database.OpenConnectionAsync();
        var task = await AddTaskAsync(context);
        var created = await EventsAsync(context);
        AssertBatch(created, "task.activity.TaskCreated", "task.plan.snapshot", "task.plan.revision");
        Assert.All(created, row => Assert.Equal(("task", task.Id), (row.AggregateType, row.AggregateId)));
        var activity = await context.TaskActivities.AsNoTracking().SingleAsync();
        var creationEvent = created.Single(x => x.EventType == "task.activity.TaskCreated");
        Assert.Equal(activity.Id, Payload(creationEvent).GetProperty("activityId").GetInt32());
        Assert.Equal(activity.CreatedAt, creationEvent.OccurredAtUtc);
        Assert.DoesNotContain(created, x => x.Payload.Contains("PRIVATE", StringComparison.Ordinal));

        context.Entry(task).Property(x => x.Version).IsModified = true;
        await context.SaveChangesAsync();
        Assert.Equal(1, task.Version);
        var manager = TaskRequests(context);
        var noOp = new UpdateTaskRequestDto
        {
            Id = task.Id, Version = task.Version, Title = task.Title, Description = task.Description,
            Category = task.Category, Priority = task.Priority, DueDate = task.DueDate
        };
        Assert.True((await manager.UpdateTask(noOp, 1)).Success);
        Assert.Equal(created.Select(x => x.EventId), (await EventsAsync(context)).Select(x => x.EventId));

        var changed = await manager.UpdateTask(Update(task, "PRIVATE edited title"), 1);
        Assert.True(changed.Success, changed.Message);
        var edited = (await EventsAsync(context)).Skip(created.Count).ToList();
        AssertBatch(edited, "task.activity.TaskDetailsUpdated", "task.plan.revision");
        Assert.NotEqual(creationEvent.CorrelationId, edited[0].CorrelationId);
        var revision = Payload(edited.Single(x => x.EventType == "task.plan.revision"));
        Assert.Equal(2, revision.GetProperty("revisionNumber").GetInt32());
        Assert.Equal("High", revision.GetProperty("priority").GetString());
        Assert.DoesNotContain(edited, x => x.Payload.Contains("PRIVATE", StringComparison.Ordinal));
    }

    [PostgreSqlFact]
    public async Task Subtask_creation_plan_edit_and_text_submission_link_generated_keys_without_text()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        await SeedPersonalAsync(context, null);
        var service = SubTasks(context);
        var item = Data(await service.CreateAsync(1, Details("PRIVATE subtask") with { AssigneeUserId = 2 }, 1));
        var created = await EventsAsync(context);
        AssertBatch(created, "subtask.activity.TaskCreated", "subtask.activity.UserAssigned", "subtask.plan.snapshot");
        Assert.All(created, row => Assert.Equal(("subtask", item.Id), (row.AggregateType, row.AggregateId)));
        var dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(4));
        item = Data(await service.UpdateAsync(1, item.Id, new()
        {
            Version = item.Version, Title = item.Title, Description = item.Description, Priority = TaskPriority.High,
            DueDate = dueDate
        }, 1));
        var plan = (await EventsAsync(context)).Skip(created.Count).ToList();
        AssertBatch(plan, "subtask.activity.TaskDetailsUpdated", "subtask.plan.revision");
        var revision = Payload(plan.Single(x => x.EventType == "subtask.plan.revision"));
        Assert.Equal(item.Version, revision.GetProperty("subTaskVersion").GetInt64());
        Assert.Equal("Medium", revision.GetProperty("previousPriority").GetString());
        Assert.Equal("High", revision.GetProperty("priority").GetString());
        Assert.Equal(JsonValueKind.Null, revision.GetProperty("previousDueDate").ValueKind);
        Assert.Equal(dueDate.ToString("yyyy-MM-dd"), revision.GetProperty("dueDate").GetString());
        item = Data(await service.StartAsync(1, item.Id, Version(item.Version), 2));
        item = Data(await service.SubmitAsync(1, item.Id, new() { Version = item.Version, Content = "PRIVATE text delivery" }, 2));
        var submitted = Assert.Single(await context.AnalyticsOutboxMessages
            .Where(x => x.EventType == "subtask.activity.SubmissionCreated").ToListAsync());
        Assert.Equal(item.CurrentSubmissionId, Payload(submitted).GetProperty("submissionId").GetInt32());
        Assert.Equal("InReview", Payload(submitted).GetProperty("toStatus").GetString());
        Assert.DoesNotContain(await EventsAsync(context), x => x.Payload.Contains("PRIVATE", StringComparison.Ordinal));
    }

    [PostgreSqlFact]
    public async Task Workspace_events_follow_audit_rows_and_both_consent_streams_are_prioritized()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var owner = Workspaces(context, 1);
        var workspace = Data(await owner.CreateAsync(new() { Name = "PRIVATE workspace name" }));
        var invitation = Data(await owner.InviteAsync(workspace.Id, new() { Username = "pg-user2" }));
        Assert.True((await Workspaces(context, 2).AcceptInvitationAsync(invitation.Id, new() { Version = invitation.Version })).Success);
        var workspaceEvents = await EventsAsync(context);
        Assert.Equal(["workspace.activity.WorkspaceCreated", "workspace.activity.UserInvited", "workspace.activity.InvitationAccepted"],
            workspaceEvents.Select(x => x.EventType));
        Assert.All(workspaceEvents, row => Assert.Equal(("workspace", workspace.Id), (row.AggregateType, row.AggregateId)));
        Assert.Equal(3, workspaceEvents.Select(x => x.CorrelationId).Distinct().Count());

        var task = await AddTaskAsync(context, consent: true);
        var service = TaskRequests(context);
        Assert.True((await service.UpdateMlConsentAsync(task.Id, new() { Granted = false, Version = task.Version }, 1)).Success);
        var policy = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion;
        Assert.True((await service.UpdateCollaborativeMlConsentAsync(task.Id,
            new() { Granted = true, Version = task.Version, PolicyVersion = policy }, 1)).Success);
        Assert.True((await service.UpdateCollaborativeMlConsentAsync(task.Id,
            new() { Granted = false, Version = task.Version }, 1)).Success);
        Assert.True((await service.UpdateCollaborativeMlConsentAsync(task.Id,
            new() { Granted = false, Version = task.Version }, 1)).Success);

        var priority = await context.AnalyticsOutboxMessages.Where(x => x.IsPriority).OrderBy(x => x.SequenceNo).ToListAsync();
        Assert.Equal(["task.ml_consent.granted", "task.ml_consent.revoked", "task.collaborative_ml_consent.granted",
            "task.collaborative_ml_consent.revoked"], priority.Select(x => x.EventType));
        Assert.All(priority, row => Assert.Equal(task.Id, row.AggregateId));
        Assert.Equal(["1.0", "1.0", policy, policy], priority.Select(x => Payload(x).GetProperty("policyVersion").GetString()));
        Assert.All(priority, row => Assert.DoesNotContain(Payload(row).EnumerateObject(), property =>
            property.Name.Contains("user", StringComparison.OrdinalIgnoreCase)));
    }

    [PostgreSqlFact]
    public async Task Outer_rollback_and_outbox_insert_failure_leave_no_rows_and_the_context_can_retry()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        await using var verify = database.CreateContext();
        await context.Database.OpenConnectionAsync();
        Guid rolledBackCommand;
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            var task = await AddTaskAsync(context);
            context.TaskMessages.Add(new() { TaskRequestId = task.Id, SenderUserId = 1, Content = "Rolled-back message" });
            await context.SaveChangesAsync();
            var staged = await EventsAsync(context);
            AssertBatch(staged, "task.activity.TaskCreated", "task.plan.snapshot", "task.plan.revision", "task.discussion.message_created");
            rolledBackCommand = staged[0].CorrelationId;
            Assert.Empty(await EventsAsync(verify));
            await transaction.RollbackAsync();
        }
        context.ChangeTracker.Clear();
        Assert.Empty(await verify.TaskRequests.ToListAsync());
        Assert.Empty(await verify.TaskMessages.ToListAsync());
        Assert.Empty(await EventsAsync(verify));

        await verify.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "AnalyticsOutboxMessages" ADD CONSTRAINT "RejectTestEvent"
            CHECK ("EventType" <> 'task.plan.snapshot') NOT VALID
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => TaskRequests(context).AddTaskRequestAsync(NewTask(), 1));
        Assert.Empty(await verify.TaskRequests.ToListAsync());
        Assert.Empty(await verify.TaskActivities.ToListAsync());
        Assert.Empty(await verify.TaskPlanningRevisions.ToListAsync());
        Assert.Empty(await EventsAsync(verify));
        await verify.Database.ExecuteSqlRawAsync("ALTER TABLE \"AnalyticsOutboxMessages\" DROP CONSTRAINT \"RejectTestEvent\"");

        // Retry the same tracked domain changes, then save again without any changes.
        await context.SaveChangesAsync();
        Assert.Equal(0, await context.SaveChangesAsync());
        var saved = await EventsAsync(verify);
        AssertBatch(saved, "task.activity.TaskCreated", "task.plan.snapshot", "task.plan.revision");
        Assert.NotEqual(rolledBackCommand, saved[0].CorrelationId);
        Assert.Single(await verify.TaskRequests.ToListAsync());
    }

    [PostgreSqlFact]
    public async Task A_stale_concurrent_task_edit_cannot_publish_outbox_rows()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var seed = database.CreateContext();
        var task = await AddTaskAsync(seed);
        var original = (await EventsAsync(seed)).Count;
        var barrier = new SaveBarrierInterceptor("INSERT INTO \"TaskPlanningRevisions\"");
        await using var first = database.CreateContext(barrier);
        await using var second = database.CreateContext(barrier);
        var results = await Task.WhenAll(TaskRequests(first).UpdateTask(Update(task, "First edit"), 1),
            TaskRequests(second).UpdateTask(Update(task, "Second edit"), 1));
        Assert.Single(results, result => result.Success);
        Assert.IsAssignableFrom<IConflictResult>(Assert.Single(results, result => !result.Success));
        var committed = (await EventsAsync(seed)).Skip(original).ToList();
        AssertBatch(committed, "task.activity.TaskDetailsUpdated", "task.plan.revision");
        Assert.Equal(2, await seed.TaskPlanningRevisions.CountAsync());
    }

    [PostgreSqlFact]
    public async Task One_bulk_activity_statement_captures_each_of_its_rows()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        context.TaskRequests.Add(TestDatabase.Task());
        await context.SaveChangesAsync();
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO "TaskActivities" ("TaskRequestId", "ActorUserId", "ActivityType")
            SELECT 1, 1, 'TaskReopened' FROM generate_series(1, 4)
            """);
        var events = await EventsAsync(context);
        AssertBatch(events, Enumerable.Repeat("task.activity.TaskReopened", 4).ToArray());
        Assert.Equal(await context.TaskActivities.OrderBy(x => x.Id).Select(x => x.Id).ToListAsync(),
            events.Select(x => Payload(x).GetProperty("activityId").GetInt32()).Order());
    }

    [PostgreSqlFact]
    public async Task Sequence_allocation_can_precede_the_commit_of_a_later_sequence()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var first = database.CreateContext();
        first.TaskRequests.AddRange(TestDatabase.Task(1), TestDatabase.Task(2));
        await first.SaveChangesAsync();
        await using var earlier = await first.Database.BeginTransactionAsync();
        first.TaskMessages.Add(new() { TaskRequestId = 1, SenderUserId = 1, Content = "First transaction" });
        first.SaveChanges();
        var staged = Assert.Single(await EventsAsync(first));

        await using var second = database.CreateContext();
        second.TaskMessages.Add(new() { TaskRequestId = 2, SenderUserId = 1, Content = "Second transaction" });
        await second.SaveChangesAsync();
        var visible = Assert.Single(await EventsAsync(second));
        Assert.True(visible.SequenceNo > staged.SequenceNo);
        await earlier.CommitAsync();
        Assert.Equal([staged.EventId, visible.EventId], (await EventsAsync(second)).Select(x => x.EventId));
    }

    [PostgreSqlFact]
    public async Task Migration_does_not_backfill_and_down_removes_the_capture_triggers()
    {
        const string previous = "20261130105446_AddTaskCollaborativeMlConsent";
        await using var database = await PostgreSqlTestDatabase.CreateAsync(previous);
        await using var context = database.CreateContext();
        var old = await AddTaskAsync(context);
        await context.Database.MigrateAsync();
        Assert.Empty(await EventsAsync(context));
        Assert.True((await TaskRequests(context).UpdateTask(Update(old, "After the migration"), 1)).Success);
        AssertBatch(await EventsAsync(context), "task.activity.TaskDetailsUpdated", "task.plan.revision");
        await context.Database.MigrateAsync(previous);
        Assert.True((await TaskRequests(context).UpdateTask(Update(old, "After reverting the migration"), 1)).Success);
        await context.Database.MigrateAsync();
        Assert.Empty(await EventsAsync(context));
        Assert.Equal("After reverting the migration", (await context.TaskRequests.AsNoTracking().SingleAsync()).Title);
    }

    internal static Task<List<AnalyticsOutboxMessage>> EventsAsync(TaskTrackerDbContext context) =>
        context.AnalyticsOutboxMessages.AsNoTracking().OrderBy(x => x.SequenceNo).ToListAsync();

    internal static JsonElement Payload(AnalyticsOutboxMessage row) => JsonSerializer.Deserialize<JsonElement>(row.Payload);

    internal static void AssertBatch(IReadOnlyList<AnalyticsOutboxMessage> rows, params string[] expected)
    {
        Assert.Equal(expected.Order(), rows.Select(x => x.EventType).Order());
        Assert.Single(rows.Select(x => x.CorrelationId).Distinct());
        Assert.Equal(rows.Count, rows.Select(x => x.EventId).Distinct().Count());
        Assert.All(rows, row =>
        {
            Assert.Equal(1, row.SchemaVersion);
            Assert.NotEqual(Guid.Empty, row.EventId);
            Assert.NotEqual(Guid.Empty, row.CorrelationId);
            Assert.Equal(row.CorrelationId, row.CausationId);
            Assert.Equal(DateTimeKind.Utc, row.OccurredAtUtc.Kind);
            Assert.Equal(JsonValueKind.Object, Payload(row).ValueKind);
        });
    }

    private static TaskRequestCreateDto NewTask(bool consent = false) => new()
    {
        Title = "PRIVATE original task", Description = "PRIVATE original notes", Category = "PRIVATE original category",
        Priority = TaskPriority.Low, MlConsentGranted = consent
    };

    private static async Task<TaskRequest> AddTaskAsync(TaskTrackerDbContext context, bool consent = false)
    {
        var result = await TaskRequests(context).AddTaskRequestAsync(NewTask(consent), 1);
        Assert.True(result.Success, result.Message);
        return await context.TaskRequests.SingleAsync();
    }

    private static UpdateTaskRequestDto Update(TaskRequest task, string title) => new()
    {
        Id = task.Id, Version = task.Version, Title = title, Description = task.Description, Category = task.Category,
        Priority = TaskPriority.High
    };
}
