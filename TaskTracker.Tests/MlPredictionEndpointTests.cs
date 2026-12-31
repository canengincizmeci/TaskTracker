using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TaskTracker.API.Controllers;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.DataAccess.Concrete.EfCore;
using TaskTracker.Entities.DTOs;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Tests;

public class MlPredictionEndpointTests
{
    private sealed class FixedCurrentUser(int userId) : ICurrentUserService
    {
        public int UserId => userId;
    }

    private sealed class FakeTimeProvider(DateTime utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void AdvanceHours(double hours) => _utcNow = _utcNow.AddHours(hours);
    }

    private sealed class StubMlPredictionClient : IMlPredictionClient
    {
        public int CallCount { get; private set; }
        public TaskMlSnapshotRequestDto? LastRequest { get; private set; }
        public MlClientResult<TaskMlPredictionResponseDto>? NextResult { get; set; }

        public Task<MlClientResult<MlServiceHealthResponseDto>> GetHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(MlClientResult<MlServiceHealthResponseDto>.Ok(new MlServiceHealthResponseDto
            {
                Status = "ready",
                ModelTrainingData = "synthetic",
                Experimental = true,
                RealWorldValidated = false,
                Models = new MlServiceHealthModelsDto
                {
                    Classification = new MlServiceHealthModelInfoDto { Name = "random_forest", Sha256 = "clf-sha" },
                    Regression = new MlServiceHealthModelInfoDto { Name = "svr", Sha256 = "reg-sha" }
                }
            }));

        public Task<MlClientResult<TaskMlPredictionResponseDto>> PredictAsync(
            TaskMlSnapshotRequestDto snapshot,
            CancellationToken ct = default)
        {
            CallCount++;
            LastRequest = snapshot;

            if (NextResult is not null)
                return Task.FromResult(NextResult);

            return Task.FromResult(MlClientResult<TaskMlPredictionResponseDto>.Ok(new TaskMlPredictionResponseDto
            {
                ModelTrainingData = "synthetic",
                Experimental = true,
                RealWorldValidated = false,
                InputSource = "provided_snapshot",
                DelayRiskAtCreation = new TaskMlDelayRiskDto
                {
                    Model = "random_forest",
                    Score = 0.5319096467332711,
                    Threshold = 0.5,
                    PredictedLate = true,
                    ModelSha256 = "clf-sha256"
                },
                RemainingTime = new TaskMlRemainingTimeDto
                {
                    Model = "svr",
                    ElapsedHours = snapshot.ElapsedHours,
                    EstimatedRemainingHours = 49.886650600782204,
                    ModelSha256 = "reg-sha256"
                }
            }));
        }
    }

    private static MlPredictionController CreateController(
        TaskTrackerDbContext context,
        int userId,
        IMlPredictionClient mlClient,
        TimeProvider timeProvider)
    {
        var dal = new EfTaskMlPredictionDal(context);
        var extractor = new TaskMlFeatureExtractor();
        var service = new TaskMlPredictionManager(dal, extractor, mlClient, timeProvider);
        return new MlPredictionController(service, new FixedCurrentUser(userId));
    }

    private static async Task GrantInferenceConsentAsync(
        TaskTrackerDbContext context,
        int userId,
        DateTime occurredAtUtc,
        bool granted = true)
    {
        context.UserMlInferenceConsentEvents.Add(new UserMlInferenceConsentEvent
        {
            UserId = userId,
            Scope = UserMlInferenceConsentEvent.ScopeExperimentalPrediction,
            Granted = granted,
            PolicyVersion = UserMlInferenceConsentEvent.CurrentPolicyVersion,
            Source = UserMlInferenceConsentEvent.SourceApi,
            OccurredAtUtc = occurredAtUtc
        });
        await context.SaveChangesAsync();
    }

    private static async Task<TaskRequest> SeedTaskAsync(
        TaskTrackerDbContext context,
        int id,
        int ownerId,
        DateTime createdAtUtc,
        int? workspaceId = null,
        int? assigneeUserId = null,
        TaskInitialAssignmentState assignmentState = TaskInitialAssignmentState.Unassigned,
        TaskVisibility visibility = TaskVisibility.Private,
        bool mlTrainingConsentGranted = false,
        bool includeSnapshot = true,
        bool includeDeadline = true,
        TaskStatus status = TaskStatus.Pending)
    {
        var dueDate = includeDeadline ? DateOnly.FromDateTime(createdAtUtc.AddDays(3)) : (DateOnly?)null;
        var task = new TaskRequest
        {
            Id = id,
            OwnerId = ownerId,
            WorkspaceId = workspaceId,
            AssigneeUserId = assigneeUserId,
            Title = "Sensitive Confidential Task Title!!",
            Description = "Sensitive description text that must never leave backend",
            Category = "Research",
            Priority = TaskPriority.High,
            Status = status,
            Activity = true,
            DueDate = dueDate,
            Visibility = visibility,
            CreatedAt = createdAtUtc,
            MlConsentGranted = mlTrainingConsentGranted,
            MlConsentGrantedAt = mlTrainingConsentGranted ? createdAtUtc : null,
            MlConsentPolicyVersion = mlTrainingConsentGranted ? TaskMlConsentEvent.CurrentPolicyVersion : null
        };
        context.TaskRequests.Add(task);

        if (includeSnapshot)
        {
            context.TaskPlanningSnapshots.Add(new TaskPlanningSnapshot
            {
                TaskRequestId = id,
                CreatedAtUtc = createdAtUtc,
                InitialUtcOffsetMinutes = 0,
                InitialPriority = TaskPriority.High,
                InitialDueDate = dueDate,
                OriginalDueAtUtc = includeDeadline ? createdAtUtc.AddHours(72) : null,
                InitialPlannedCalendarDays = includeDeadline ? 3 : null,
                InitialPlannedDurationSeconds = includeDeadline ? 72 * 3600L : null,
                InitialAssignmentState = assignmentState,
                IsWorkspaceTask = workspaceId.HasValue,
                InitialVisibility = visibility,
                InitialTitleLength = task.Title.Length,
                InitialDescriptionLength = task.Description.Length
            });
        }

        context.TaskActivities.Add(new TaskActivity
        {
            TaskRequestId = id,
            ActorUserId = ownerId,
            ActivityType = TaskActivityType.TaskCreated,
            CreatedAt = createdAtUtc
        });

        await context.SaveChangesAsync();
        return task;
    }

    [Fact]
    public async Task PredictTask_supports_personal_shared_workspace_assigned_and_collaborative_tasks()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        // Workspace with user 1 (Owner) and user 2 (Member)
        var workspace = new Workspace
        {
            Id = 10,
            Name = "ML Workspace",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true, JoinedAt = t0.AddDays(-1) },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Member, IsActive = true, JoinedAt = t0.AddDays(-1) }
            ]
        };
        context.Workspaces.Add(workspace);
        await context.SaveChangesAsync();

        // 1. Personal task owned by user 1
        await SeedTaskAsync(context, id: 1, ownerId: 1, createdAtUtc: t0);

        // 2. Shared personal task owned by user 1, shared with user 2 (View)
        await SeedTaskAsync(context, id: 2, ownerId: 1, createdAtUtc: t0, visibility: TaskVisibility.Shared);
        context.TaskShares.Add(new TaskShare
        {
            TaskRequestId = 2,
            SharedWithUserId = 2,
            Permission = TaskPermission.View,
            SharedAt = t0
        });

        // 3. Workspace task owned by user 1, viewed by workspace member user 2
        await SeedTaskAsync(context, id: 3, ownerId: 1, createdAtUtc: t0, workspaceId: 10);

        // 4. Assigned / Delegated workspace task (assigned to user 2)
        await SeedTaskAsync(
            context, id: 4, ownerId: 1, createdAtUtc: t0, workspaceId: 10,
            assigneeUserId: 2, assignmentState: TaskInitialAssignmentState.Delegated,
            status: TaskStatus.InProgress);
        context.TaskActivities.Add(new TaskActivity
        {
            TaskRequestId = 4,
            ActorUserId = 2,
            ActivityType = TaskActivityType.WorkStarted,
            FromStatus = TaskStatus.Pending,
            ToStatus = TaskStatus.InProgress,
            CreatedAt = t0.AddHours(6)
        });

        // 5. Collaborative task with submission & rework across user 1 and user 2
        await SeedTaskAsync(
            context, id: 5, ownerId: 1, createdAtUtc: t0, workspaceId: 10,
            assigneeUserId: 2, assignmentState: TaskInitialAssignmentState.Delegated,
            status: TaskStatus.InReview);
        context.TaskActivities.AddRange(
        [
            new TaskActivity
            {
                TaskRequestId = 5, ActorUserId = 2, ActivityType = TaskActivityType.WorkStarted,
                FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress, CreatedAt = t0.AddHours(4)
            },
            new TaskActivity
            {
                TaskRequestId = 5, ActorUserId = 2, ActivityType = TaskActivityType.SubmissionCreated,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InReview, CreatedAt = t0.AddHours(10)
            },
            new TaskActivity
            {
                TaskRequestId = 5, ActorUserId = 1, ActivityType = TaskActivityType.ChangesRequested,
                FromStatus = TaskStatus.InReview, ToStatus = TaskStatus.InProgress, CreatedAt = t0.AddHours(14)
            },
            new TaskActivity
            {
                TaskRequestId = 5, ActorUserId = 2, ActivityType = TaskActivityType.SubmissionCreated,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InReview, CreatedAt = t0.AddHours(20)
            }
        ]);
        await context.SaveChangesAsync();

        await GrantInferenceConsentAsync(context, userId: 1, t0);
        await GrantInferenceConsentAsync(context, userId: 2, t0);

        var timeProvider = new FakeTimeProvider(t0.AddHours(24));
        var stubClient = new StubMlPredictionClient();

        // User 1 predicts personal task (1)
        var c1 = CreateController(context, userId: 1, stubClient, timeProvider);
        var r1 = Assert.IsType<OkObjectResult>(await c1.PredictTask(1));
        var p1 = Assert.IsType<TaskExperimentalPredictionResponseDto>(r1.Value);
        Assert.Equal(1, p1.TaskId);
        Assert.Equal("synthetic", p1.ModelTrainingData);
        Assert.True(p1.Experimental);
        Assert.False(p1.RealWorldValidated);
        Assert.Equal(0, stubClient.LastRequest!.IsWorkspaceTask);

        // User 2 predicts shared personal task (2)
        var c2 = CreateController(context, userId: 2, stubClient, timeProvider);
        var r2 = Assert.IsType<OkObjectResult>(await c2.PredictTask(2));
        var p2 = Assert.IsType<TaskExperimentalPredictionResponseDto>(r2.Value);
        Assert.Equal(2, p2.TaskId);
        Assert.Equal("Shared", stubClient.LastRequest!.InitialVisibility);

        // User 2 predicts workspace task (3)
        var r3 = Assert.IsType<OkObjectResult>(await c2.PredictTask(3));
        Assert.IsType<TaskExperimentalPredictionResponseDto>(r3.Value);
        Assert.Equal(1, stubClient.LastRequest!.IsWorkspaceTask);

        // User 2 predicts assigned workspace task (4)
        var r4 = Assert.IsType<OkObjectResult>(await c2.PredictTask(4));
        Assert.IsType<TaskExperimentalPredictionResponseDto>(r4.Value);
        Assert.Equal("Delegated", stubClient.LastRequest!.InitialAssignmentState);
        Assert.Equal("InProgress", stubClient.LastRequest.CurrentState);
        Assert.Equal(18.0, stubClient.LastRequest.InProgressHours, 6);

        // User 2 predicts collaborative task (5)
        var r5 = Assert.IsType<OkObjectResult>(await c2.PredictTask(5));
        Assert.IsType<TaskExperimentalPredictionResponseDto>(r5.Value);
        Assert.Equal("InReview", stubClient.LastRequest!.CurrentState);
        Assert.Equal(1, stubClient.LastRequest.ReworkCount);
        Assert.Equal(2, stubClient.LastRequest.ReviewCount);
        Assert.Equal(5, stubClient.CallCount);
    }

    [Fact]
    public async Task PredictTask_enforces_task_authorization_and_blocks_unauthorized_users()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        context.Workspaces.Add(new Workspace
        {
            Id = 20,
            Name = "Restricted Workspace",
            Members =
            [
                new WorkspaceMember { UserId = 1, Role = WorkspaceRole.Owner, IsActive = true, JoinedAt = t0.AddDays(-1) },
                new WorkspaceMember { UserId = 2, Role = WorkspaceRole.Member, IsActive = false, JoinedAt = t0.AddDays(-2), RemovedAt = t0.AddHours(-1) }
            ]
        });
        await context.SaveChangesAsync();

        await SeedTaskAsync(context, id: 10, ownerId: 1, createdAtUtc: t0, visibility: TaskVisibility.Public);
        await SeedTaskAsync(context, id: 11, ownerId: 1, createdAtUtc: t0, workspaceId: 20);

        // User 3 has inference consent, but NO access to task 10 or 11
        await GrantInferenceConsentAsync(context, userId: 3, t0);
        // User 2 was removed from workspace 20
        await GrantInferenceConsentAsync(context, userId: 2, t0);

        var timeProvider = new FakeTimeProvider(t0.AddHours(24));
        var stubClient = new StubMlPredictionClient();

        var user3Controller = CreateController(context, userId: 3, stubClient, timeProvider);
        var personalDenied = Assert.IsType<ObjectResult>(await user3Controller.PredictTask(10));
        Assert.Equal(StatusCodes.Status403Forbidden, personalDenied.StatusCode);

        var removedMemberController = CreateController(context, userId: 2, stubClient, timeProvider);
        var workspaceDenied = Assert.IsType<ObjectResult>(await removedMemberController.PredictTask(11));
        Assert.Equal(StatusCodes.Status403Forbidden, workspaceDenied.StatusCode);

        var missingTask = Assert.IsType<NotFoundObjectResult>(await user3Controller.PredictTask(9999));
        Assert.Equal(StatusCodes.Status404NotFound, missingTask.StatusCode);

        Assert.Equal(0, stubClient.CallCount);
    }

    [Fact]
    public async Task PredictTask_requires_separate_inference_consent_and_rejects_training_consent_as_substitute()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        // Task has MlConsentGranted = true (training dataset consent), but user has NO inference consent
        await SeedTaskAsync(context, id: 20, ownerId: 1, createdAtUtc: t0, mlTrainingConsentGranted: true);

        var timeProvider = new FakeTimeProvider(t0.AddHours(24));
        var stubClient = new StubMlPredictionClient();
        var controller = CreateController(context, userId: 1, stubClient, timeProvider);

        // 1. Blocked before inference consent
        var denied = Assert.IsType<ObjectResult>(await controller.PredictTask(20));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
        Assert.Equal(0, stubClient.CallCount);

        // 2. Grant inference consent via endpoint
        var consentResult = Assert.IsType<OkObjectResult>(await controller.UpdateConsent(new UpdateMlInferenceConsentDto
        {
            Granted = true,
            PolicyVersion = UserMlInferenceConsentEvent.CurrentPolicyVersion,
            Source = UserMlInferenceConsentEvent.SourceApi
        }));
        var status = Assert.IsType<MlInferenceConsentStatusDto>(consentResult.Value);
        Assert.True(status.Granted);

        // 3. Prediction now succeeds
        var ok = Assert.IsType<OkObjectResult>(await controller.PredictTask(20));
        Assert.IsType<TaskExperimentalPredictionResponseDto>(ok.Value);
        Assert.Equal(1, stubClient.CallCount);

        // 4. Withdraw inference consent -> blocked again
        timeProvider.AdvanceHours(1);
        var withdrawResult = Assert.IsType<OkObjectResult>(await controller.UpdateConsent(new UpdateMlInferenceConsentDto
        {
            Granted = false,
            PolicyVersion = UserMlInferenceConsentEvent.CurrentPolicyVersion,
            Source = UserMlInferenceConsentEvent.SourcePrivacyCenter
        }));
        Assert.False(Assert.IsType<MlInferenceConsentStatusDto>(withdrawResult.Value).Granted);

        var blockedAgain = Assert.IsType<ObjectResult>(await controller.PredictTask(20));
        Assert.Equal(StatusCodes.Status403Forbidden, blockedAgain.StatusCode);
        Assert.Equal(1, stubClient.CallCount);

        // 5. Verify append-only immutability on UserMlInferenceConsentEvent
        var trackedEvent = await context.UserMlInferenceConsentEvents.FirstAsync();
        context.UserMlInferenceConsentEvents.Remove(trackedEvent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task PredictTask_prevents_future_data_leakage_and_returns_422_for_ineligible_tasks()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        await SeedTaskAsync(context, id: 30, ownerId: 1, createdAtUtc: t0, status: TaskStatus.InReview);
        context.TaskActivities.AddRange(
        [
            new TaskActivity
            {
                TaskRequestId = 30, ActorUserId = 1, ActivityType = TaskActivityType.WorkStarted,
                FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress, CreatedAt = t0.AddHours(6)
            },
            // Event at 26h must NOT leak into 24h checkpoint when evaluated at 30h
            new TaskActivity
            {
                TaskRequestId = 30, ActorUserId = 1, ActivityType = TaskActivityType.SubmissionCreated,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InReview, CreatedAt = t0.AddHours(26)
            }
        ]);

        // Task without snapshot
        await SeedTaskAsync(context, id: 31, ownerId: 1, createdAtUtc: t0, includeSnapshot: false);
        await GrantInferenceConsentAsync(context, userId: 1, t0);

        var timeProvider = new FakeTimeProvider(t0.AddHours(30));
        var stubClient = new StubMlPredictionClient();
        var controller = CreateController(context, userId: 1, stubClient, timeProvider);

        var ok = Assert.IsType<OkObjectResult>(await controller.PredictTask(30));
        var response = Assert.IsType<TaskExperimentalPredictionResponseDto>(ok.Value);
        Assert.True(response.Checkpoint.IsHistoricalCheckpoint);
        Assert.Equal(24, response.Checkpoint.CheckpointElapsedHours);
        Assert.Equal(6.0, response.Checkpoint.CheckpointLagHours, 6);
        Assert.Equal("InProgress", stubClient.LastRequest!.CurrentState);
        Assert.Equal(0, stubClient.LastRequest.ReviewCount);

        var ineligible = Assert.IsType<UnprocessableEntityObjectResult>(await controller.PredictTask(31));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, ineligible.StatusCode);
        Assert.Equal(1, stubClient.CallCount);
    }

    [Fact]
    public async Task PredictTask_degrades_gracefully_when_ml_service_is_unavailable_without_affecting_core_tasks()
    {
        using var database = new TestDatabase();
        await using var context = database.CreateContext();
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        await SeedTaskAsync(context, id: 40, ownerId: 1, createdAtUtc: t0);
        await GrantInferenceConsentAsync(context, userId: 1, t0);

        var timeProvider = new FakeTimeProvider(t0.AddHours(24));
        var stubClient = new StubMlPredictionClient
        {
            NextResult = MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.ConnectionError,
                "Connection refused")
        };
        var controller = CreateController(context, userId: 1, stubClient, timeProvider);

        var unavailable = Assert.IsType<ObjectResult>(await controller.PredictTask(40));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailable.StatusCode);

        stubClient.NextResult = MlClientResult<TaskMlPredictionResponseDto>.Fail(
            MlClientFailureKind.InvalidResponse,
            "Provenance mismatch");
        var badGateway = Assert.IsType<ObjectResult>(await controller.PredictTask(40));
        Assert.Equal(StatusCodes.Status502BadGateway, badGateway.StatusCode);

        // Core task retrieval continues working normally
        var taskManager = TaskCollaborationTestServices.TaskRequests(context);
        var coreTaskResult = await taskManager.GetTaskById(40, 1);
        Assert.True(coreTaskResult.Success);
        Assert.Equal(40, coreTaskResult.Data.Id);
    }
}
