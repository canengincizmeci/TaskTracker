using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Text.Json;
using TaskTracker.Analytics.Worker;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;
using Fixture = TaskTracker.Tests.PostgreSqlAnalyticsWorkerTests.Fixture;

namespace TaskTracker.Tests;

public class PostgreSqlCreationDelayDatasetTests
{
    private const string GitSha = "0d9211740a267f1e215cb4cb4d6668bc7d703181";
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [PostgreSqlFact]
    public async Task Creation_features_and_binary_labels_match_CSV_fixtures_across_deadline_edits_and_offsets()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var before = await SeedAsync(db, -330, -1);
        var exact = await SeedAsync(db, 180, 0);
        var late = await SeedAsync(db, 840, 1);
        before.Task.DueDate = before.InitialDate.AddDays(-1);
        late.Task.DueDate = late.InitialDate.AddDays(2);
        db.TaskPlanningRevisions.AddRange(Revision(before), Revision(late));
        await db.SaveChangesAsync();
        await fixture.DrainAsync();

        var scope = new CreationDelayScope(1);
        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var cutoff = Cutoff();
        var reference = await dataset.BuildAsync(scope, cutoff);
        var repeated = await dataset.BuildAsync(scope, cutoff);
        Assert.Equal(reference.Signature, repeated.Signature);
        Assert.Equal(reference.Manifest.SourceCheckpointSha256, repeated.Manifest.SourceCheckpointSha256);
        var rows = await dataset.ReadAsync(reference, scope);
        Assert.Equal(rows, await dataset.ReadAsync(repeated, scope));
        Assert.Equal(3, rows.Count);

        var csvRecords = await new EfTaskMlDatasetDal(db).GetAuthorizedRecordsAsync(1);
        Assert.NotNull(csvRecords);
        var csv = csvRecords.Select(TaskMlDatasetManager.EvaluateRecord).ToDictionary(r => r.TaskId);
        foreach (var (row, proof) in rows.Zip(reference.Manifest.Lineage))
        {
            var assertion = csv[proof.SourceTaskId];
            Assert.True(assertion.IsEligible);
            Assert.Equal(assertion.IsLate, row.IsLate);
            Assert.Equal(assertion.OriginalDueAtUtc, row.OriginalDueAtUtc);
            Assert.Equal(assertion.InitialUtcOffsetMinutes, row.InitialUtcOffsetMinutes);
            Assert.Equal(assertion.CreatedHourLocal, row.CreatedHourLocal);
            Assert.Equal(assertion.CreatedDayOfWeek, row.CreatedDayOfWeek);
            Assert.Equal(assertion.InitialPriority, row.InitialPriority);
            Assert.Equal(row.CreatedAtUtc, row.PredictionAtUtc);
            Assert.Equal("completed_direct", row.OutcomeKind);
            Assert.Null(row.EligibilityReason);
            Assert.Equal(proof.SnapshotEventId, row.SnapshotEventId);
        }
        Assert.False(rows[0].IsLate);
        Assert.Equal(rows[1].CompletedAtUtc, rows[1].OriginalDueAtUtc);
        Assert.False(rows[1].IsLate);
        Assert.True(rows[2].IsLate);
        Assert.Equal(3, rows.Select(r => r.TaskKey).Distinct().Count());

        var tampered = reference with { Manifest = reference.Manifest with { LabelCutoffAtUtc = cutoff.AddSeconds(-1) } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => dataset.ReadAsync(tampered, scope));
        await Assert.ThrowsAsync<InvalidOperationException>(() => dataset.ReadAsync(reference, new(2)));
    }

    [PostgreSqlFact]
    public async Task Eligibility_keeps_legacy_open_cancelled_and_reopened_out_and_preserves_the_fixed_cutoff()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await SeedAsync(db, 0, null, snapshot: false);
        await SeedAsync(db, 0, null, deadline: false);
        await SeedAsync(db, 0, null);
        var cancelled = await SeedAsync(db, 0, null);
        cancelled.Task.Status = TaskStatus.Cancelled;
        db.TaskActivities.Add(Activity(cancelled.Task, cancelled.CreatedAt.AddHours(1), TaskActivityType.TaskCancelled,
            TaskStatus.Pending, TaskStatus.Cancelled));
        var reopened = await SeedAsync(db, 0, -10);
        reopened.Task.Status = TaskStatus.Pending;
        var reopenAt = reopened.DueAt!.Value.AddSeconds(10);
        db.TaskActivities.Add(Activity(reopened.Task, reopenAt, TaskActivityType.TaskReopened, TaskStatus.Completed,
            TaskStatus.Pending));
        await db.SaveChangesAsync();
        await fixture.DrainAsync();

        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var current = await dataset.BuildAsync(new(1), Cutoff());
        Assert.Empty(await dataset.ReadAsync(current, new(1)));
        Assert.Equal(1, current.Manifest.Exclusions["missing_initial_snapshot"]);
        Assert.Equal(1, current.Manifest.Exclusions["missing_initial_deadline"]);
        Assert.Equal(1, current.Manifest.Exclusions["unfinished"]);
        Assert.Equal(1, current.Manifest.Exclusions["cancelled"]);
        Assert.Equal(1, current.Manifest.Exclusions["reopened_unfinished"]);

        var beforeReopen = await dataset.BuildAsync(new(1, TaskId: reopened.Task.Id), reopenAt.AddSeconds(-1));
        var row = Assert.Single(await dataset.ReadAsync(beforeReopen, beforeReopen.Manifest.Scope));
        Assert.False(row.IsLate);
        var csvRecord = Assert.Single((await new EfTaskMlDatasetDal(db).GetAuthorizedRecordsAsync(1))!,
            x => x.TaskId == reopened.Task.Id);
        Assert.Equal("reopened_unfinished", TaskMlDatasetManager.EvaluateRecord(csvRecord).ExclusionReasonCode);
    }

    [PostgreSqlFact]
    public async Task Review_completion_needs_collaborative_grants_and_the_same_submission_and_is_purged_on_delete()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var item = await SeedAsync(db, 120, 5, review: true);
        var scope = new CreationDelayScope(1, TaskId: item.Task.Id);
        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        await fixture.DrainAsync();
        var withheld = await dataset.BuildAsync(scope, Cutoff());
        Assert.Empty(withheld.Manifest.Lineage);
        await GrantCollaborationAsync(db, item.Task.Id);
        await fixture.DrainAsync();
        var reference = await dataset.BuildAsync(scope, Cutoff());
        var published = Assert.Single(await dataset.ReadAsync(reference, scope));
        Assert.True(published.IsLate);
        Assert.Equal("completed_review_approved", published.OutcomeKind);
        var sourceRecord = Assert.Single((await new EfTaskMlDatasetDal(db).GetAuthorizedRecordsAsync(1))!);
        Assert.Equal(TaskMlDatasetManager.EvaluateRecord(sourceRecord).IsLate, published.IsLate);

        await using var deleting = fixture.Source.CreateContext();
        var deleted = await TaskCollaborationTestServices.TaskRequests(deleting).DeleteTask(item.Task.Id, 1);
        Assert.True(deleted.Success, deleted.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dataset.ReadAsync(reference, scope));
        await fixture.DrainAsync();
        Assert.Empty((await dataset.BuildAsync(scope, Cutoff())).Manifest.Lineage);
    }

    [PostgreSqlFact]
    public async Task Unverified_creation_and_a_review_for_the_wrong_submission_never_become_training_rows()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var legacyPayload = await SeedAsync(db, 0, 1);
        var uncorrelated = await SeedAsync(db, 0, 1);
        var wrongReview = await SeedAsync(db, 0, 1, review: true, wrongReview: true);
        await GrantCollaborationAsync(db, wrongReview.Task.Id);
        await fixture.DrainAsync();
        await using var edit = fixture.Connections.Target.CreateCommand("""
            UPDATE analytics.events SET payload = payload - 'originalDueAtUtc'
            WHERE source_task_id = @legacy AND event_type = 'task.plan.snapshot';
            UPDATE analytics.events SET correlation_id = gen_random_uuid()
            WHERE source_task_id = @uncorrelated AND event_type = 'task.plan.snapshot';
            """);
        edit.Parameters.AddWithValue("legacy", legacyPayload.Task.Id);
        edit.Parameters.AddWithValue("uncorrelated", uncorrelated.Task.Id);
        await edit.ExecuteNonQueryAsync();

        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var reference = await dataset.BuildAsync(new(1), Cutoff());
        Assert.Empty(reference.Manifest.Lineage);
        Assert.Equal(1, reference.Manifest.Exclusions["incomplete_or_inconsistent_snapshot_payload"]);
        Assert.Equal(1, reference.Manifest.Exclusions["unverified_creation_command"]);
        Assert.Equal(1, reference.Manifest.Exclusions["incomplete_or_inconsistent_lifecycle"]);
        var csv = (await new EfTaskMlDatasetDal(db).GetAuthorizedRecordsAsync(1))!;
        Assert.All(csv.Select(TaskMlDatasetManager.EvaluateRecord), row => Assert.True(row.IsEligible));
    }

    [PostgreSqlFact]
    public async Task Late_completion_delivery_requires_a_new_reference_and_replay_is_idempotent()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var item = await SeedAsync(db, 0, 5);
        var claimed = await fixture.Outbox.ClaimAsync(Guid.NewGuid(), 20, default);
        var delayed = Assert.Single(claimed, e => e.EventType == "task.activity.TaskCompleted");
        var creation = Assert.Single(claimed, e => e.EventType == "task.activity.TaskCreated");
        Assert.True(creation.SequenceNo < delayed.SequenceNo);
        foreach (var e in claimed.Where(e => e.EventId != delayed.EventId && e.EventId != creation.EventId))
            Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(e, default));
        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var scope = new CreationDelayScope(1, TaskId: item.Task.Id);
        var cutoff = Cutoff();
        var incomplete = await dataset.BuildAsync(scope, cutoff);
        Assert.Equal(1, incomplete.Manifest.Exclusions["incomplete_or_inconsistent_lifecycle"]);
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(delayed, default));
        Assert.Equal(DeliveryOutcome.Duplicate, await fixture.Delivery.ProcessAsync(delayed, default));
        Assert.Empty(await dataset.ReadAsync(incomplete, scope));
        Assert.Empty((await dataset.BuildAsync(scope, cutoff)).Manifest.Lineage);
        Assert.Equal(DeliveryOutcome.Delivered, await fixture.Delivery.ProcessAsync(creation, default));
        var reconciled = await dataset.BuildAsync(scope, cutoff);
        Assert.Single(await dataset.ReadAsync(reconciled, scope));
        Assert.NotEqual(incomplete.Manifest.SourceCheckpointSha256, reconciled.Manifest.SourceCheckpointSha256);
    }

    [PostgreSqlFact]
    public async Task Build_waits_for_inflight_source_revoke_and_old_references_fail_even_before_the_worker_purges()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var item = await SeedAsync(db, 0, 0);
        await fixture.DrainAsync();
        var scope = new CreationDelayScope(1, TaskId: item.Task.Id);
        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var cutoff = Cutoff();
        var original = await dataset.BuildAsync(scope, cutoff);
        Assert.Single(await dataset.ReadAsync(original, scope));

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "TaskRequests" SET "MlConsentGranted" = false, "MlConsentRevokedAt" = CURRENT_TIMESTAMP
            WHERE "Id" = {item.Task.Id}
            """);
        db.TaskMlConsentEvents.Add(new()
        {
            TaskRequestId = item.Task.Id, ActorUserId = 1, Granted = false, OccurredAtUtc = Cutoff(),
            PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion
        });
        await db.SaveChangesAsync();
        var building = dataset.BuildAsync(scope, cutoff);
        await using var observer = fixture.Source.CreateContext();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await observer.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()
                AND wait_event_type = 'Lock' AND query LIKE '%FOR NO KEY UPDATE%') AS "Value"
            """).SingleAsync(deadline.Token))
        {
            Assert.False(building.IsCompleted, "Dataset publication must wait for the source write.");
            await Task.Delay(50, deadline.Token);
        }
        await transaction.CommitAsync();

        Assert.Empty((await building).Manifest.Lineage);
        Assert.True(await fixture.CountTaskEventsAsync(item.Task.Id) > 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dataset.ReadAsync(original, scope));

        await using var granting = fixture.Source.CreateContext();
        var version = await granting.TaskRequests.Where(t => t.Id == item.Task.Id).Select(t => t.Version).SingleAsync();
        var grant = await TaskCollaborationTestServices.TaskRequests(granting).UpdateMlConsentAsync(item.Task.Id,
            new() { Granted = true, Version = version, PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion }, 1);
        Assert.True(grant.Success, grant.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dataset.ReadAsync(original, scope));
        await fixture.DrainAsync();
        Assert.Empty((await dataset.BuildAsync(scope, cutoff)).Manifest.Lineage);
    }

    [PostgreSqlFact]
    public async Task Workspace_scope_invalidation_blocks_a_signed_reference_before_target_purge()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        var workspace = new Workspace
        {
            Name = "Dataset fixture workspace",
            Members =
            [
                new() { UserId = 1, Role = WorkspaceRole.Owner, JoinedAt = Cutoff().Date.AddDays(-4) },
                new() { UserId = 2, Role = WorkspaceRole.Member, JoinedAt = Cutoff().Date.AddDays(-4) }
            ]
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        var item = await SeedAsync(db, 180, -1, review: true, workspaceId: workspace.Id);
        await GrantCollaborationAsync(db, item.Task.Id);
        await fixture.DrainAsync();
        var scope = new CreationDelayScope(1, workspace.Id, item.Task.Id);
        var dataset = new CreationDelayDataset(fixture.Connections, Key, GitSha);
        var reference = await dataset.BuildAsync(scope, Cutoff());
        Assert.True(Assert.Single(await dataset.ReadAsync(reference, scope)).IsWorkspaceTask);

        var member = await db.WorkspaceMembers.AsNoTracking().SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 2);
        var removed = await TaskCollaborationTestServices.Workspaces(db, 1).RemoveMemberAsync(workspace.Id, 2,
            new() { Version = member.Version });
        Assert.True(removed.Success, removed.Message);
        Assert.True(await db.AnalyticsOutboxMessages.AnyAsync(x => x.AggregateId == item.Task.Id &&
            x.EventType == ClaimedEvent.ScopeInvalidated));
        Assert.True(await fixture.CountTaskEventsAsync(item.Task.Id) > 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dataset.ReadAsync(reference, scope));
        await fixture.DrainAsync();
        Assert.Equal(0, await fixture.CountTaskEventsAsync(item.Task.Id));
    }

    [PostgreSqlFact]
    public async Task Operator_command_builds_a_signed_reference_and_reads_JSON_without_source_user_identifiers()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Source.CreateContext();
        await SeedAsync(db, -330, 1);
        await fixture.DrainAsync();
        var referenceJson = await RunCommandAsync(fixture, null, "creation-delay", "build", "1", "-", "-", Cutoff().ToString("O"));
        using var reference = JsonDocument.Parse(referenceJson);
        Assert.Equal("creation_delay_v1", reference.RootElement.GetProperty("manifest").GetProperty("dataset_version").GetString());
        var export = await RunCommandAsync(fixture, referenceJson, "creation-delay", "read", "1", "-", "-");
        using var rows = JsonDocument.Parse(export);
        var row = Assert.Single(rows.RootElement.EnumerateArray());
        Assert.True(row.GetProperty("is_late").GetBoolean());
        Assert.True(row.TryGetProperty("snapshot_event_id", out _));
        Assert.False(row.TryGetProperty("source_task_id", out _));
        Assert.False(row.TryGetProperty("requester_user_id", out _));
    }

    private static async Task<string> RunCommandAsync(Fixture fixture, string? input, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(CreationDelayDataset).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["ConnectionStrings__AnalyticsSource"] = fixture.Source.ConnectionString;
        start.Environment["ConnectionStrings__AnalyticsTarget"] = fixture.Target.ConnectionString;
        start.Environment["TASKTRACKER_DATASET_KEY"] = Convert.ToBase64String(Key);
        start.Environment["TASKTRACKER_DATASET_GIT_SHA"] = GitSha;
        using var process = Process.Start(start)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            if (input is not null) await process.StandardInput.WriteAsync(input.AsMemory(), deadline.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            Assert.True(process.ExitCode == 0, await stderr);
            return await stdout;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static async Task GrantCollaborationAsync(TaskTrackerDbContext db, int taskId)
    {
        var manager = TaskCollaborationTestServices.TaskRequests(db);
        foreach (var actor in new[] { 1, 2 })
        {
            var version = await db.TaskRequests.AsNoTracking().Where(x => x.Id == taskId).Select(x => x.Version).SingleAsync();
            var result = await manager.UpdateCollaborativeMlConsentAsync(taskId,
                new() { Version = version, Granted = true, PolicyVersion = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion }, actor);
            Assert.True(result.Success, result.Message);
        }
    }

    private sealed record Seeded(TaskRequest Task, DateTime CreatedAt, DateOnly InitialDate, DateTime? DueAt);

    private static async Task<Seeded> SeedAsync(TaskTrackerDbContext db, int offset, int? completionDeltaSeconds,
        bool snapshot = true, bool deadline = true, bool review = false, bool wrongReview = false, int? workspaceId = null)
    {
        var created = Cutoff().Date.AddDays(-3).AddHours(9);
        var localDate = DateOnly.FromDateTime(created.AddMinutes(offset));
        var dueDate = localDate.AddDays(1);
        var due = deadline ? TaskPlanningSnapshot.ComputeOriginalDueAtUtc(dueDate, offset) : (DateTime?)null;
        var task = TestDatabase.Task();
        task.Id = 0;
        task.WorkspaceId = workspaceId;
        task.CreatedAt = created;
        task.DueDate = deadline ? dueDate : null;
        task.MlConsentGranted = true;
        task.MlConsentGrantedAt = created;
        task.MlConsentPolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion;
        if (review) task.AssigneeUserId = 2;
        db.TaskRequests.Add(task);
        db.TaskMlConsentEvents.Add(new() { TaskRequest = task, ActorUserId = 1, Granted = true, OccurredAtUtc = created,
            PolicyVersion = TaskMlConsentEvent.CurrentPolicyVersion });
        db.TaskActivities.Add(Activity(task, created, TaskActivityType.TaskCreated, null, null));
        if (snapshot)
        {
            db.TaskPlanningSnapshots.Add(new()
            {
                TaskRequest = task, CreatedAtUtc = created, InitialUtcOffsetMinutes = offset, InitialPriority = task.Priority,
                InitialDueDate = task.DueDate, OriginalDueAtUtc = due, InitialPlannedCalendarDays = deadline ? 1 : null,
                InitialPlannedDurationSeconds = due.HasValue ? (long)Math.Round((due.Value - created).TotalSeconds) : null,
                InitialAssignmentState = review ? TaskInitialAssignmentState.Delegated : TaskInitialAssignmentState.Unassigned,
                InitialVisibility = task.Visibility, IsWorkspaceTask = workspaceId.HasValue,
                InitialTitleLength = task.Title.Length, InitialDescriptionLength = task.Description.Length
            });
        }
        if (review)
        {
            if (!workspaceId.HasValue)
                db.TaskShares.Add(new() { TaskRequest = task, SharedWithUserId = 2, SharedAt = created, Permission = TaskPermission.Edit });
            db.TaskActivities.Add(new() { TaskRequest = task, ActorUserId = 1, TargetUserId = 2, CreatedAt = created,
                ActivityType = TaskActivityType.UserAssigned });
        }
        await db.SaveChangesAsync();
        if (completionDeltaSeconds.HasValue)
        {
            task.Status = TaskStatus.Completed;
            var completed = due!.Value.AddSeconds(completionDeltaSeconds.Value);
            if (review)
            {
                var submission = new TaskSubmission { TaskRequest = task, SubmittedByUserId = 2, RevisionNumber = 1,
                    CreatedAt = created.AddMinutes(5), Content = "fixture" };
                var reviewed = submission;
                if (wrongReview)
                {
                    reviewed = new TaskSubmission { TaskRequest = task, SubmittedByUserId = 2, RevisionNumber = 2,
                        CreatedAt = created.AddMinutes(6), Content = "unrelated revision" };
                }
                var decision = new TaskSubmissionReview { TaskSubmission = reviewed, ReviewerUserId = 1,
                    Decision = TaskReviewDecision.Approved, CreatedAt = completed };
                db.TaskActivities.Add(Activity(task, created.AddMinutes(1), TaskActivityType.WorkStarted,
                    TaskStatus.Pending, TaskStatus.InProgress, 2));
                db.TaskActivities.Add(Activity(task, submission.CreatedAt, TaskActivityType.SubmissionCreated, TaskStatus.InProgress,
                    TaskStatus.InReview, 2, submission));
                db.TaskActivities.Add(Activity(task, completed, TaskActivityType.SubmissionApproved, TaskStatus.InReview,
                    TaskStatus.Completed, 1, reviewed, decision));
            }
            else
                db.TaskActivities.Add(Activity(task, completed, TaskActivityType.TaskCompleted, TaskStatus.Pending, TaskStatus.Completed));
            await db.SaveChangesAsync();
        }
        return new(task, created, dueDate, due);
    }

    private static TaskActivity Activity(TaskRequest task, DateTime time, TaskActivityType type, TaskStatus? from,
        TaskStatus? to, int actor = 1, TaskSubmission? submission = null, TaskSubmissionReview? review = null) => new()
        {
            TaskRequest = task, ActorUserId = actor, CreatedAt = time, ActivityType = type, FromStatus = from, ToStatus = to,
            Submission = submission, Review = review
        };

    private static TaskPlanningRevision Revision(Seeded seeded) => new()
    {
        TaskRequestId = seeded.Task.Id, ChangedByUserId = 1, RevisionNumber = 2, ChangedAt = seeded.CreatedAt.AddHours(2),
        Title = seeded.Task.Title, Description = seeded.Task.Description, Category = seeded.Task.Category,
        Priority = seeded.Task.Priority, DueDate = seeded.Task.DueDate
    };

    private static DateTime Cutoff()
    {
        var now = DateTime.UtcNow;
        return new(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
    }
}
