using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using TaskTracker.Analytics.Worker;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Core.Utilities.Results;
using TaskTracker.DataAccess.Abstract;
using TaskTracker.DataAccess.Concrete.EfCore;
using TaskTracker.Entities.DTOs;
using static TaskTracker.Tests.SubTaskWorkflowTests;
using static TaskTracker.Tests.TaskCollaborationTestServices;

namespace TaskTracker.Tests;

public class PostgreSqlG41GovernanceTests
{
    private const string OwnerPolicy = TaskMlConsentEvent.CurrentPolicyVersion;
    private const string CollabPolicy = TaskCollaborativeMlConsentEvent.CurrentPolicyVersion;

    [PostgreSqlFact]
    public async Task G4_F01_Retroactive_and_regranted_consent_never_authorizes_earlier_snapshots_in_csv_export()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var tasks = TaskRequests(context);
        var dataset = MlDatasets(context);

        // 1. Task created without consent, then granted retroactively after creation.
        Assert.True((await tasks.AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Retroactive personal", Description = "Created without consent", Category = "G41",
            MlConsentGranted = false
        }, 1)).Success);
        var retroId = await context.TaskRequests.Where(x => x.Title == "Retroactive personal").Select(x => x.Id).SingleAsync();
        await Task.Delay(25);
        Assert.True((await tasks.UpdateMlConsentAsync(retroId,
            new UpdateTaskMlConsentDto { Granted = true, Version = 0, PolicyVersion = OwnerPolicy }, 1)).Success);

        // 2. Task created with consent, revoked, then re-granted.
        Assert.True((await tasks.AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Revoked then regranted", Description = "Initial consent", Category = "G41",
            MlConsentGranted = true
        }, 1)).Success);
        var regrantId = await context.TaskRequests.Where(x => x.Title == "Revoked then regranted").Select(x => x.Id).SingleAsync();
        Assert.True((await tasks.UpdateMlConsentAsync(regrantId,
            new UpdateTaskMlConsentDto { Granted = false, Version = 0 }, 1)).Success);
        Assert.True((await tasks.UpdateMlConsentAsync(regrantId,
            new UpdateTaskMlConsentDto { Granted = true, Version = 1, PolicyVersion = OwnerPolicy }, 1)).Success);

        // 3. Legitimate task created with unbroken initial consent.
        Assert.True((await tasks.AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Valid unbroken", Description = "Unbroken consent", Category = "G41",
            MlConsentGranted = true
        }, 1)).Success);
        var validId = await context.TaskRequests.Where(x => x.Title == "Valid unbroken").Select(x => x.Id).SingleAsync();

        var export = Data(await dataset.ExportCsvAsync(1));
        var exportedRow = Assert.Single(export.Rows);
        Assert.Equal(validId, exportedRow.TaskId);
        Assert.Equal(validId, Assert.Single(Data(await dataset.AnalyzeEligibilityAsync(1))).TaskId);
    }

    [PostgreSqlFact]
    public async Task G4_F02_Concurrent_export_and_withdrawal_serialize_without_emitting_withdrawn_data()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        int taskId;
        await using (var setup = database.CreateContext())
        {
            Assert.True((await TaskRequests(setup).AddTaskRequestAsync(new TaskRequestCreateDto
            {
                Title = "Concurrent export", Description = "Lock serialization", Category = "G41",
                MlConsentGranted = true
            }, 1)).Success);
            taskId = await setup.TaskRequests.Select(x => x.Id).SingleAsync();
        }

        // Ordering A: Export acquires FOR SHARE lock first; withdrawal blocks on FOR NO KEY UPDATE until export commits audit.
        await using (var exportCtx = database.CreateContext())
        await using (var withdrawCtx = database.CreateContext())
        {
            var dal = new EfTaskMlDatasetDal(exportCtx);
            var exportLocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseExport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var exportTask = dal.ExecuteLockedExportAsync(1, null, snapshot =>
            {
                exportLocked.TrySetResult();
                releaseExport.Task.GetAwaiter().GetResult();
                return new TaskMlDatasetExportAuditWrite
                {
                    ExportId = Guid.NewGuid(),
                    ExportType = MlDatasetExportAudit.DirectCsvExportType,
                    EligibleOnly = false,
                    SchemaVersion = TaskPlanningSnapshot.CurrentSchemaVersion,
                    OwnerPolicyVersion = OwnerPolicy,
                    CollaborativePolicyVersion = CollabPolicy,
                    ConsentEpochSha256 = snapshot.ConsentEpochSha256,
                    ContentSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("locked-csv"))),
                    SourceHighWatermark = snapshot.SourceHighWatermark,
                    TotalRowCount = snapshot.Records.Count,
                    EligibleRowCount = 0,
                    VerificationOutcome = "verified",
                    CreatedAtUtc = DateTime.UtcNow
                };
            });

            await exportLocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var withdrawTask = TaskRequests(withdrawCtx).UpdateMlConsentAsync(taskId,
                new UpdateTaskMlConsentDto { Granted = false, Version = 0 }, 1);
            await Task.Delay(150);
            Assert.False(withdrawTask.IsCompleted);

            releaseExport.TrySetResult();
            var snapshotResult = await exportTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(snapshotResult.Records);
            var withdrawResult = await withdrawTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(withdrawResult.Success);
        }

        // Ordering B: Withdrawal committed before export -> subsequent export must exclude the task.
        await using (var verifyCtx = database.CreateContext())
        {
            var postWithdraw = Data(await MlDatasets(verifyCtx).ExportCsvAsync(1));
            Assert.Empty(postWithdraw.Rows);
        }
    }

    [PostgreSqlFact]
    public async Task G4_F04_Solo_workspace_admin_rejoin_requires_fresh_owner_consent_in_export_and_worker()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var analyticsDb = await PostgreSqlTestDatabase.CreateEmptyAsync();

        int workspaceId;
        int taskId;
        int preRemovalMsgId;
        await using (var db = database.CreateContext())
        {
            var workspace = new Workspace
            {
                Name = "Solo Admin Rejoin",
                Members =
                [
                    new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true },
                    new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Admin, IsActive = true }
                ]
            };
            db.Workspaces.Add(workspace);
            await db.SaveChangesAsync();
            workspaceId = workspace.Id;

            // 1-2. Initial workspace access + valid owner consent on solo task.
            var created = Data(await TaskRequests(db).AddWorkspaceTaskAsync(workspaceId, new WorkspaceTaskCreateDto
            {
                Title = "Solo admin task", Description = "No collaborators", Category = "G41",
                MlConsentGranted = true
            }, 2));
            taskId = created.Id!.Value;
            Assert.True(created.MlConsent!.Granted);
            Assert.Single(Data(await MlDatasets(db).ExportCsvAsync(2, workspaceId)).Rows);

            preRemovalMsgId = Data(await Create(db).SendMessageAsync(taskId, 2, "Pre-removal message")).Id;
            Assert.True((await TaskRequests(db).CompleteTaskAsync(taskId, new TaskWorkflowCommandDto { Version = 0 }, 2)).Success);

            // 3. Membership removal of Workspace Admin (user 2).
            var adminMember = await db.WorkspaceMembers.SingleAsync(x => x.WorkspaceId == workspaceId && x.UserId == 2);
            Assert.True((await Workspaces(db, 1).RemoveMemberAsync(workspaceId, 2,
                new WorkspaceVersionDto { Version = adminMember.Version })).Success);

            // 4. Workspace Admin rejoining.
            var invite = Data(await Workspaces(db, 1).InviteAsync(workspaceId, new() { Username = "pg-user2" }));
            Assert.True((await Workspaces(db, 2).AcceptInvitationAsync(invite.Id, new() { Version = invite.Version })).Success);

            // 5. Export & GetTaskById before fresh consent -> MUST be blocked.
            var reloaded = Data(await TaskRequests(db).GetTaskById(taskId, 2));
            Assert.False(reloaded.MlConsent!.Granted);
            Assert.Empty(Data(await MlDatasets(db).ExportCsvAsync(1, workspaceId)).Rows);
            Assert.Empty(Data(await MlDatasets(db).ExportCsvAsync(2, workspaceId)).Rows);
        }

        // Verify Analytics Worker SourceConsent also blocks solo workspace rejoin before fresh consent.
        await using var connections = new WorkerConnections(database.ConnectionString, analyticsDb.ConnectionString);
        var consent = new SourceConsent(connections, Options.Create(new WorkerOptions()));
        var messagePayload = $"{{\"taskId\":{taskId},\"messageId\":{preRemovalMsgId},\"attachmentCount\":0}}";
        var envelope = new ClaimedEvent(999999, Guid.NewGuid(), "task.discussion.message_created", 1,
            "task", taskId, DateTime.UtcNow, Guid.NewGuid(), Guid.NewGuid(), "TaskMessages", preRemovalMsgId.ToString(),
            messagePayload, Guid.NewGuid(), Guid.NewGuid(), 1);
        var safeEvent = SafeEvent.Parse(envelope);
        var eval = await consent.EvaluateAsync(safeEvent, default);
        Assert.NotEqual(ConsentVerdict.Authorized, eval.Verdict);

        // 6-7. Explicit fresh consent after rejoin -> GetTaskById shows Granted = true; SourceConsent authorizes post-rejoin events,
        // while direct CSV export still refuses to retroactively export the pre-removal creation snapshot.
        await using (var freshDb = database.CreateContext())
        {
            var version = await freshDb.TaskRequests.Where(x => x.Id == taskId).Select(x => x.Version).SingleAsync();
            Assert.True((await TaskRequests(freshDb).UpdateMlConsentAsync(taskId,
                new UpdateTaskMlConsentDto { Granted = true, Version = version, PolicyVersion = OwnerPolicy }, 2)).Success);
            var afterFresh = Data(await TaskRequests(freshDb).GetTaskById(taskId, 2));
            Assert.True(afterFresh.MlConsent!.Granted);
            Assert.Empty(Data(await MlDatasets(freshDb).ExportCsvAsync(2, workspaceId)).Rows);

            var postRejoinMsg = Data(await Create(freshDb).SendMessageAsync(taskId, 2, "Post-rejoin message"));
            var outboxRow = await freshDb.AnalyticsOutboxMessages
                .Where(x => x.AggregateId == taskId && x.SourceType == "TaskMessages" && x.SourceKey == postRejoinMsg.Id.ToString())
                .SingleAsync();
            var postEnvelope = new ClaimedEvent(outboxRow.SequenceNo, outboxRow.EventId, outboxRow.EventType, 1,
                outboxRow.AggregateType, outboxRow.AggregateId, outboxRow.OccurredAtUtc, outboxRow.CorrelationId,
                outboxRow.CausationId, outboxRow.SourceType, outboxRow.SourceKey, outboxRow.Payload,
                Guid.NewGuid(), Guid.NewGuid(), 1);
            var postEval = await consent.EvaluateAsync(SafeEvent.Parse(postEnvelope), default);
            Assert.Equal(ConsentVerdict.Authorized, postEval.Verdict);
        }
    }

    [PostgreSqlFact]
    public async Task G4_F05_Workspace_member_removal_with_subtask_assignment_emits_priority_invalidation()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        var workspace = new Workspace
        {
            Name = "SubTask Assignment Removal",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Member, IsActive = true }
            ]
        };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();

        var task = Data(await TaskRequests(db).AddWorkspaceTaskAsync(workspace.Id, new WorkspaceTaskCreateDto
        {
            Title = "Parent", Description = "Has subtask assignment", Category = "G41", MlConsentGranted = true
        }, 1));
        var taskId = task.Id!.Value;

        var child = Data(await SubTasks(db).CreateAsync(taskId, new CreateSubTaskDto
        {
            Title = "Child", Description = "Multi-assignee", Priority = TaskPriority.Medium, AssigneeUserIds = [2]
        }, 1));
        Assert.NotNull(child);

        // Clear outbox rows to isolate the member removal trigger output.
        var member = await db.WorkspaceMembers.SingleAsync(x => x.WorkspaceId == workspace.Id && x.UserId == 2);
        Assert.True((await Workspaces(db, 1).RemoveMemberAsync(workspace.Id, 2,
            new WorkspaceVersionDto { Version = member.Version })).Success);

        var invalidations = await db.AnalyticsOutboxMessages
            .Where(x => x.AggregateType == "task" && x.AggregateId == taskId && x.EventType == "task.consent_scope.invalidated")
            .ToListAsync();
        var invalidation = Assert.Single(invalidations);
        Assert.True(invalidation.IsPriority);
        Assert.Equal("WorkspaceMembers", invalidation.SourceType);
    }

    [PostgreSqlFact]
    public async Task G4_F07_Owner_consent_requires_current_policy_version_and_outbox_preserves_dynamic_policy_versions()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Policy check", Description = "Owner policy validation", Category = "G41", MlConsentGranted = false
        }, 1)).Success);
        var taskId = await db.TaskRequests.Select(x => x.Id).SingleAsync();

        var missingVersion = await TaskRequests(db).UpdateMlConsentAsync(taskId,
            new UpdateTaskMlConsentDto { Granted = true, Version = 0 }, 1);
        Assert.IsAssignableFrom<IConflictResult>(missingVersion);

        var staleVersion = await TaskRequests(db).UpdateMlConsentAsync(taskId,
            new UpdateTaskMlConsentDto { Granted = true, Version = 0, PolicyVersion = "0.9" }, 1);
        Assert.IsAssignableFrom<IConflictResult>(staleVersion);

        var validGrant = await TaskRequests(db).UpdateMlConsentAsync(taskId,
            new UpdateTaskMlConsentDto { Granted = true, Version = 0, PolicyVersion = OwnerPolicy }, 1);
        Assert.True(validGrant.Success);

        // Verify trigger preserves non-hardcoded policy versions in AnalyticsOutboxMessages.
        db.TaskMlConsentEvents.Add(new TaskMlConsentEvent
        {
            TaskRequestId = taskId,
            ActorUserId = 1,
            Granted = true,
            OccurredAtUtc = DateTime.UtcNow,
            PolicyVersion = "2.0-preview"
        });
        await db.SaveChangesAsync();

        var latestConsentOutbox = await db.AnalyticsOutboxMessages
            .Where(x => x.AggregateId == taskId && x.SourceType == "TaskMlConsentEvents")
            .OrderByDescending(x => x.SequenceNo)
            .FirstAsync();
        Assert.Contains("\"2.0-preview\"", latestConsentOutbox.Payload);
    }

    [PostgreSqlFact]
    public async Task G4_F09_Direct_csv_export_persists_immutable_audit_record_with_provenance_headers()
    {
        await using var database = await PostgreSqlTestDatabase.CreateAsync();
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Sensitive Secret Title", Description = "Private Description", Category = "G41",
            MlConsentGranted = true
        }, 1)).Success);

        var controller = new MlDatasetController(MlDatasets(db), new StubCurrentUser(1))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var action = await controller.ExportCsv();
        var fileResult = Assert.IsType<FileContentResult>(action);
        Assert.Equal("text/csv; charset=utf-8", fileResult.ContentType);

        var headers = controller.Response.Headers;
        Assert.Equal(TaskPlanningSnapshot.CurrentSchemaVersion, headers[MlDatasetController.SchemaVersionHeader].ToString());
        Assert.True(Guid.TryParse(headers[MlDatasetController.ExportIdHeader].ToString(), out var exportId));
        var contentHash = headers[MlDatasetController.ContentSha256Header].ToString();
        Assert.Equal(64, contentHash.Length);
        Assert.Equal(64, headers[MlDatasetController.ConsentEpochHeader].ToString().Length);

        var audit = await db.MlDatasetExportAudits.SingleAsync(x => x.Id == exportId);
        Assert.Equal(1, audit.InitiatingUserId);
        Assert.Equal(MlDatasetExportAudit.DirectCsvExportType, audit.ExportType);
        Assert.Equal(OwnerPolicy, audit.OwnerPolicyVersion);
        Assert.Equal(CollabPolicy, audit.CollaborativePolicyVersion);
        Assert.Equal(contentHash, audit.ContentSha256);
        Assert.Equal(1, audit.TotalRowCount);
        Assert.Equal("verified", audit.VerificationOutcome);

        var csvText = Encoding.UTF8.GetString(fileResult.FileContents);
        Assert.DoesNotContain("Sensitive Secret Title", csvText);
        Assert.DoesNotContain("Private Description", csvText);

        var updateErr = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlRawAsync("""UPDATE "MlDatasetExportAudits" SET "VerificationOutcome" = 'tampered'"""));
        Assert.Equal("55000", updateErr.SqlState);
    }

    [PostgreSqlFact]
    public async Task G4_1_Migration_upgrades_existing_schema_and_supports_clean_rollback()
    {
        const string previous = "20261205200554_AddNotificationTemplateRevision";
        await using var database = await PostgreSqlTestDatabase.CreateAsync(previous);
        await using var db = database.CreateContext();

        Assert.True((await TaskRequests(db).AddTaskRequestAsync(new TaskRequestCreateDto
        {
            Title = "Pre-G41", Description = "Legacy row", Category = "G41", MlConsentGranted = true
        }, 1)).Success);

        await db.Database.MigrateAsync();
        var task = await db.TaskRequests.AsNoTracking().SingleAsync();
        Assert.True(task.MlConsentGranted);
        Assert.Empty(await db.MlDatasetExportAudits.AsNoTracking().ToListAsync());

        await db.Database.MigrateAsync(previous);
        Assert.Single(await db.TaskRequests.AsNoTracking().ToListAsync());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.MlDatasetExportAudits.AsNoTracking().ToListAsync());
    }

    private sealed class StubCurrentUser(int userId) : ICurrentUserService
    {
        public int UserId => userId;
    }
}
