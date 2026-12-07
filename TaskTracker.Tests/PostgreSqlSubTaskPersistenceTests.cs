using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;

namespace TaskTracker.Tests;

public class PostgreSqlSubTaskPersistenceTests
{
    [PostgreSqlFact]
    public async Task Assignment_activity_identifies_the_exact_period_and_records_review_exit_on_removal()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        await SubTaskWorkflowTests.SeedPersonalAsync(context);
        var service = TaskCollaborationTestServices.SubTasks(context);
        var child = await SubTaskWorkflowTests.StartDelegatedAsync(service, 2, "Activity source");
        var oldPeriod = Assert.Single(child.Participants).AssignmentId;
        child = SubTaskWorkflowTests.Data(await service.SubmitAsync(1, child.Id,
            new() { Version = child.Version, Content = "Synthetic work" }, 2));
        var submitted = child.CurrentSubmissionId;
        child = SubTaskWorkflowTests.Data(await service.SetAssignmentsAsync(1, child.Id,
            new() { Version = child.Version, UserIds = [], RemovalReason = "Scope changed" }, 1));
        child = SubTaskWorkflowTests.Data(await service.SetAssignmentsAsync(1, child.Id,
            new() { Version = child.Version, UserIds = [2] }, 1));
        var newPeriod = Assert.Single(child.Participants).AssignmentId;
        Assert.NotEqual(oldPeriod, newPeriod);

        var records = await context.SubTaskActivities.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(oldPeriod, Assert.Single(records, a => a.ActivityType == TaskActivityType.WorkStarted).AssignmentId);
        Assert.Equal(oldPeriod, (await context.SubTaskSubmissions.SingleAsync(s => s.Id == submitted)).AssignmentId);
        var removal = Assert.Single(records, a => a.ActivityType == TaskActivityType.UserUnassigned);
        Assert.Equal(oldPeriod, removal.AssignmentId);
        Assert.Equal(TaskTracker.Core.Utilities.Enums.TaskStatus.InReview, removal.FromStatus);
        Assert.Equal(TaskTracker.Core.Utilities.Enums.TaskStatus.Pending, removal.ToStatus);
        Assert.Equal([oldPeriod, newPeriod], records.Where(a => a.ActivityType == TaskActivityType.UserAssigned).Select(a => a.AssignmentId));
        var events = await context.AnalyticsOutboxMessages.Where(e => e.AggregateType == "subtask" &&
            e.AggregateId == child.Id && e.EventType == "subtask.activity.UserUnassigned").ToListAsync();
        var entry = Assert.Single(events);
        using var payload = JsonDocument.Parse(entry.Payload);
        Assert.Equal(removal.Id, payload.RootElement.GetProperty("activityId").GetInt32());
        Assert.Equal("InReview", payload.RootElement.GetProperty("fromStatus").GetString());
        Assert.Equal("Pending", payload.RootElement.GetProperty("toStatus").GetString());
        Assert.DoesNotContain("Scope changed", entry.Payload);
        Assert.Equal(oldPeriod, payload.RootElement.GetProperty("assignmentId").GetInt32());
    }

    [PostgreSqlFact]
    public async Task Upgrade_backfills_current_review_and_keeps_other_authors_unlinked()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync("20261204134251_SeparateTaskReopeningDetails");
        await using var context = database.CreateContext();
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO "TaskRequests" ("Id","Title","Description","Category","Priority","Status","Visibility","OwnerId","SharedCount")
            VALUES (1,'Parent','Parent','Tests','Medium','Pending',0,1,0);
            INSERT INTO "SubTasks" ("Id","TaskRequestId","CreatedByUserId","AssigneeUserId","Title","Description","Status","Priority")
            VALUES (1,1,1,2,'Child','Child','InReview','Medium');
            INSERT INTO "SubTaskSubmissions" ("Id","TaskRequestId","SubTaskId","SubmittedByUserId","RevisionNumber","Content")
            VALUES (10,1,1,3,1,'Earlier evidence'), (11,1,1,2,2,'Current evidence');
            INSERT INTO "SubTaskSubmissionReviews" ("SubTaskSubmissionId","ReviewerUserId","Decision")
            VALUES (10,1,'Approved');
            """);

        await context.Database.MigrateAsync();

        var assignment = await context.SubTaskAssignments.SingleAsync();
        Assert.Equal(2, assignment.UserId);
        Assert.Null(assignment.AssignedAtUtc);
        Assert.Null(assignment.AssignedByUserId);
        var submissions = await context.SubTaskSubmissions.OrderBy(x => x.Id).ToListAsync();
        Assert.Null(submissions[0].AssignmentId);
        Assert.Equal(assignment.Id, submissions[1].AssignmentId);
        Assert.Equal(1, submissions[1].ParticipantRevision);
        Assert.Equal(10, (await context.SubTaskSubmissionReviews.SingleAsync()).SubTaskSubmissionId);
    }

    [PostgreSqlFact]
    public async Task Upgrade_preserves_existing_parent_submission_and_attachment()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync("20261117181846_AddInvitationMessagesAndTaskAttachments");
        await using var context = database.CreateContext();
        const string submissionContent = "Original evidence";
        // Seed the old schema directly because it lacks the current task consent columns.
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH parent AS (
                INSERT INTO "TaskRequests" ("Title", "Description", "Category", "Priority", "Status", "Visibility",
                    "OwnerId", "SharedCount")
                VALUES ('Workflow task', 'A task for workflow tests', 'Tests', 'Medium', 'Pending', 0, 1, 0)
                RETURNING "Id"
            ), submission AS (
                INSERT INTO "TaskSubmissions" ("TaskRequestId", "SubmittedByUserId", "RevisionNumber", "Content")
                SELECT "Id", 2, 1, {submissionContent} FROM parent
                RETURNING "Id", "TaskRequestId"
            )
            INSERT INTO "TaskAttachments" ("TaskRequestId", "UploaderUserId", "Kind", "TaskSubmissionId",
                "OriginalFileName", "StorageKey", "ContentType", "SizeBytes", "CreatedAt", "IsDeleted")
            SELECT "TaskRequestId", 2, 2, "Id", 'work.txt', 'original', 'text/plain', 4, CURRENT_TIMESTAMP, FALSE
            FROM submission
            """);

        await context.Database.MigrateAsync();
        Assert.Equal(0, (await context.TaskRequests.SingleAsync()).Version);
        var submission = await context.TaskSubmissions.SingleAsync();
        Assert.Equal(submissionContent, submission.Content);
        var original = await context.TaskAttachments.SingleAsync();
        Assert.Equal(TaskAttachmentKind.Submission, original.Kind);
        Assert.Equal(submission.Id, original.TaskSubmissionId);
        Assert.Null(original.SubTaskSubmissionId);
        Assert.Empty(await context.SubTasks.ToListAsync());
    }

    [PostgreSqlFact]
    public async Task Migrated_schema_enforces_revision_review_audit_and_parent_scope_constraints()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        context.TaskRequests.AddRange(TestDatabase.Task(1), TestDatabase.Task(2));
        var first = new SubTask { TaskRequestId = 1, CreatedByUserId = 1, Title = "First", Description = "One" };
        var sibling = new SubTask { TaskRequestId = 1, CreatedByUserId = 1, Title = "Second", Description = "Two" };
        context.SubTasks.AddRange(first, sibling);
        await context.SaveChangesAsync();
        var firstRevision = new SubTaskSubmission
        {
            TaskRequestId = 1, SubTaskId = first.Id, SubmittedByUserId = 2, RevisionNumber = 1, Content = "First delivery"
        };
        var siblingRevision = new SubTaskSubmission
        {
            TaskRequestId = 1, SubTaskId = sibling.Id, SubmittedByUserId = 2, RevisionNumber = 1, Content = "Second delivery"
        };
        context.SubTaskSubmissions.AddRange(firstRevision, siblingRevision);
        await context.SaveChangesAsync();
        var review = new SubTaskSubmissionReview
        {
            SubTaskSubmissionId = firstRevision.Id, ReviewerUserId = 1, Decision = TaskReviewDecision.Approved
        };
        var attachment = new TaskAttachment
        {
            TaskRequestId = 1, SubTaskSubmissionId = firstRevision.Id, UploaderUserId = 2, Kind = TaskAttachmentKind.SubTaskSubmission,
            OriginalFileName = "work.txt", StorageKey = "evidence", ContentType = "text/plain", SizeBytes = 4
        };
        var activity = new SubTaskActivity
        {
            TaskRequestId = 1, SubTaskId = first.Id, ActorUserId = 2, ActivityType = TaskActivityType.SubmissionCreated,
            SubmissionId = firstRevision.Id
        };
        context.AddRange(review, attachment, activity);
        await context.SaveChangesAsync();

        async Task Reject(string sqlState, FormattableString sql)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(sql));
            Assert.Equal(sqlState, error.SqlState);
        }

        await Reject(PostgresErrorCodes.UniqueViolation, $"""
            INSERT INTO "SubTaskSubmissions" ("TaskRequestId", "SubTaskId", "SubmittedByUserId", "RevisionNumber", "Content")
            VALUES (1, {first.Id}, 2, 1, 'Duplicate revision')
            """);
        await Reject(PostgresErrorCodes.UniqueViolation, $"""
            INSERT INTO "SubTaskSubmissionReviews" ("SubTaskSubmissionId", "ReviewerUserId", "Decision")
            VALUES ({firstRevision.Id}, 1, 'Approved')
            """);
        await Reject(PostgresErrorCodes.CheckViolation, $"""
            UPDATE "SubTaskSubmissionReviews" SET "Decision" = 'Invalid' WHERE "Id" = {review.Id}
            """);
        await Reject(PostgresErrorCodes.CheckViolation, $"""
            UPDATE "SubTaskSubmissionReviews" SET "Decision" = 'ChangesRequested', "Feedback" = {"\t\n\u0085\u2028\u2029"} WHERE "Id" = {review.Id}
            """);
        await Reject(PostgresErrorCodes.CheckViolation, $"""
            UPDATE "SubTasks" SET "DeletedByUserId" = 2 WHERE "Id" = {first.Id}
            """);
        await Reject(PostgresErrorCodes.CheckViolation, $"""
            UPDATE "TaskAttachments" SET "Kind" = 0 WHERE "Id" = {attachment.Id}
            """);
        await Reject(PostgresErrorCodes.ForeignKeyViolation, $"""
            INSERT INTO "SubTaskSubmissions" ("TaskRequestId", "SubTaskId", "SubmittedByUserId", "RevisionNumber", "Content")
            VALUES (2, {first.Id}, 2, 2, 'Wrong parent')
            """);
        await Reject(PostgresErrorCodes.ForeignKeyViolation, $"""
            UPDATE "TaskAttachments" SET "TaskRequestId" = 2 WHERE "Id" = {attachment.Id}
            """);
        await Reject(PostgresErrorCodes.ForeignKeyViolation, $"""
            UPDATE "SubTaskActivities" SET "TaskRequestId" = 2 WHERE "Id" = {activity.Id}
            """);
        await Reject(PostgresErrorCodes.ForeignKeyViolation, $"""
            UPDATE "SubTaskActivities" SET "SubmissionId" = {siblingRevision.Id} WHERE "Id" = {activity.Id}
            """);
        await Reject(PostgresErrorCodes.ForeignKeyViolation, $"""
            INSERT INTO "SubTaskActivities" ("TaskRequestId", "SubTaskId", "ActorUserId", "ActivityType", "SubmissionId", "ReviewId")
            VALUES (1, {sibling.Id}, 1, 'SubmissionApproved', {siblingRevision.Id}, {review.Id})
            """);
    }
}
