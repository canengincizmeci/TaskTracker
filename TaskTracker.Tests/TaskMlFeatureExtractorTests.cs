using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Tests;

public class TaskMlFeatureExtractorTests
{
    private readonly TaskMlFeatureExtractor _extractor = new();

    private static (TaskRequest Task, TaskPlanningSnapshot Snapshot, List<TaskActivity> Activities) CreateBaselineTask(
        DateTime? createdAtUtc = null,
        int offsetMinutes = 0,
        DateOnly? initialDueDate = null,
        double plannedDurationHours = 72.0)
    {
        var created = createdAtUtc ?? new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var dueDate = initialDueDate ?? DateOnly.FromDateTime(created.AddHours(plannedDurationHours));
        var originalDueAtUtc = created.AddHours(plannedDurationHours);

        var task = new TaskRequest
        {
            Id = 101,
            OwnerId = 1,
            WorkspaceId = 5,
            AssigneeUserId = 1,
            Title = "Initial Title Of 34 Characters!!",
            Description = new string('d', 180),
            Category = "Engineering",
            Priority = TaskPriority.High,
            Status = TaskStatus.Pending,
            Activity = true,
            DueDate = dueDate,
            Visibility = TaskVisibility.Shared,
            CreatedAt = created
        };

        var snapshot = new TaskPlanningSnapshot
        {
            Id = 1,
            TaskRequestId = task.Id,
            CreatedAtUtc = created,
            InitialUtcOffsetMinutes = offsetMinutes,
            InitialPriority = TaskPriority.High,
            InitialDueDate = dueDate,
            OriginalDueAtUtc = originalDueAtUtc,
            InitialPlannedCalendarDays = 3,
            InitialPlannedDurationSeconds = (long)(plannedDurationHours * 3600),
            InitialAssignmentState = TaskInitialAssignmentState.SelfAssigned,
            IsWorkspaceTask = true,
            InitialVisibility = TaskVisibility.Shared,
            InitialTitleLength = 34,
            InitialDescriptionLength = 180
        };

        var activities = new List<TaskActivity>
        {
            new()
            {
                Id = 1,
                TaskRequestId = task.Id,
                ActorUserId = 1,
                ActivityType = TaskActivityType.TaskCreated,
                CreatedAt = created
            }
        };

        return (task, snapshot, activities);
    }

    [Fact]
    public void Extract_uses_immutable_planning_snapshot_ignoring_later_task_mutations()
    {
        var (task, snapshot, activities) = CreateBaselineTask(
            createdAtUtc: new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), // 10:00 local at UTC+3 (Tuesday = 2)
            offsetMinutes: 180,
            plannedDurationHours: 72.0);

        // Mutate mutable TaskRequest fields after creation
        task.Title = "Completely different much shorter";
        task.Description = "Short";
        task.Priority = TaskPriority.Low;
        task.DueDate = DateOnly.FromDateTime(task.CreatedAt.AddDays(30));
        task.Visibility = TaskVisibility.Public;
        task.AssigneeUserId = 99;
        task.WorkspaceId = null;

        var result = _extractor.Extract(task, snapshot, activities, snapshot.CreatedAtUtc);

        Assert.True(result.IsEligible);
        Assert.NotNull(result.SnapshotRequest);
        var req = result.SnapshotRequest!;
        Assert.Equal(72.0, req.InitialPlannedDurationHours, 6);
        Assert.Equal(2, req.InitialPriorityLevel); // High
        Assert.Equal(10, req.CreatedHourLocal);
        Assert.Equal((int)DayOfWeek.Tuesday, req.CreatedDayOfWeek);
        Assert.Equal(1, req.IsWorkspaceTask);
        Assert.Equal(34, req.InitialTitleLength);
        Assert.Equal(180, req.InitialDescriptionLength);
        Assert.Equal("SelfAssigned", req.InitialAssignmentState);
        Assert.Equal("Shared", req.InitialVisibility);
    }

    [Fact]
    public void Extract_at_checkpoint_zero_produces_valid_initial_pending_snapshot()
    {
        var (task, snapshot, activities) = CreateBaselineTask();

        var result = _extractor.Extract(task, snapshot, activities, snapshot.CreatedAtUtc);

        Assert.True(result.IsEligible);
        Assert.NotNull(result.Checkpoint);
        Assert.False(result.Checkpoint!.IsHistoricalCheckpoint);
        Assert.Equal(0, result.Checkpoint.CheckpointElapsedHours);
        Assert.Equal(0.0, result.Checkpoint.CheckpointLagHours, 6);

        var req = result.SnapshotRequest!;
        Assert.Equal(0, req.ElapsedHours);
        Assert.Equal("Pending", req.CurrentState);
        Assert.Equal(0.0, req.StateAgeHours, 6);
        Assert.Equal(0.0, req.InProgressHours, 6);
        Assert.Equal(0.0, req.InReviewHours, 6);
        Assert.Equal(0, req.ReworkCount);
        Assert.Equal(0, req.ReviewCount);
    }

    [Fact]
    public void Extract_at_checkpoint_24_matches_python_example_workflow_semantics()
    {
        var (task, snapshot, activities) = CreateBaselineTask();
        var t0 = snapshot.CreatedAtUtc;
        task.Status = TaskStatus.InProgress;

        activities.Add(new TaskActivity
        {
            Id = 2,
            TaskRequestId = task.Id,
            ActorUserId = 1,
            ActivityType = TaskActivityType.WorkStarted,
            FromStatus = TaskStatus.Pending,
            ToStatus = TaskStatus.InProgress,
            CreatedAt = t0.AddHours(6)
        });

        var result = _extractor.Extract(task, snapshot, activities, t0.AddHours(24));

        Assert.True(result.IsEligible);
        Assert.False(result.Checkpoint!.IsHistoricalCheckpoint);
        Assert.Equal(24, result.Checkpoint.CheckpointElapsedHours);

        var req = result.SnapshotRequest!;
        Assert.Equal(24, req.ElapsedHours);
        Assert.Equal("InProgress", req.CurrentState);
        Assert.Equal(18.0, req.StateAgeHours, 6);
        Assert.Equal(18.0, req.InProgressHours, 6);
        Assert.Equal(0.0, req.InReviewHours, 6);
        Assert.Equal(0, req.ReworkCount);
        Assert.Equal(0, req.ReviewCount);
    }

    [Fact]
    public void Extract_computes_multi_step_review_and_rework_durations_and_counts()
    {
        var (task, snapshot, activities) = CreateBaselineTask();
        var t0 = snapshot.CreatedAtUtc;
        task.Status = TaskStatus.InReview;

        activities.AddRange(
        [
            new TaskActivity
            {
                Id = 2, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.WorkStarted,
                FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress,
                CreatedAt = t0.AddHours(4)
            },
            new TaskActivity
            {
                Id = 3, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.SubmissionCreated,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InReview,
                CreatedAt = t0.AddHours(14)
            },
            new TaskActivity
            {
                Id = 4, TaskRequestId = task.Id, ActorUserId = 2,
                ActivityType = TaskActivityType.ChangesRequested,
                FromStatus = TaskStatus.InReview, ToStatus = TaskStatus.InProgress,
                CreatedAt = t0.AddHours(20)
            },
            new TaskActivity
            {
                Id = 5, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.SubmissionCreated,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InReview,
                CreatedAt = t0.AddHours(30)
            }
        ]);

        // Evaluate at 48h: Pending 4h, InProgress (14-4)+(30-20)=20h, InReview (20-14)+(48-30)=24h
        var result = _extractor.Extract(task, snapshot, activities, t0.AddHours(48));

        Assert.True(result.IsEligible);
        var req = result.SnapshotRequest!;
        Assert.Equal(48, req.ElapsedHours);
        Assert.Equal("InReview", req.CurrentState);
        Assert.Equal(18.0, req.StateAgeHours, 6);
        Assert.Equal(20.0, req.InProgressHours, 6);
        Assert.Equal(24.0, req.InReviewHours, 6);
        Assert.Equal(1, req.ReworkCount);
        Assert.Equal(2, req.ReviewCount);
    }

    [Fact]
    public void Extract_prevents_future_data_leakage_and_marks_historical_checkpoint_explicitly()
    {
        var (task, snapshot, activities) = CreateBaselineTask();
        var t0 = snapshot.CreatedAtUtc;
        task.Status = TaskStatus.InReview;

        activities.AddRange(
        [
            new TaskActivity
            {
                Id = 2, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.WorkStarted,
                FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress,
                CreatedAt = t0.AddHours(6)
            },
            // Event occurs at t=26h, AFTER the 24h checkpoint!
            new TaskActivity
            {
                Id = 3, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.SubmissionCreated,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InReview,
                CreatedAt = t0.AddHours(26)
            }
        ]);

        var result = _extractor.Extract(task, snapshot, activities, t0.AddHours(30));

        Assert.True(result.IsEligible);
        Assert.NotNull(result.Checkpoint);
        Assert.True(result.Checkpoint!.IsHistoricalCheckpoint);
        Assert.Equal(24, result.Checkpoint.CheckpointElapsedHours);
        Assert.Equal(30.0, result.Checkpoint.ActualElapsedHours, 6);
        Assert.Equal(6.0, result.Checkpoint.CheckpointLagHours, 6);
        Assert.Equal(t0.AddHours(24), result.Checkpoint.CheckpointAtUtc);

        // Must reflect state at t=24h (InProgress, 0 reviews), NOT t=26h/30h (InReview, 1 review)
        var req = result.SnapshotRequest!;
        Assert.Equal(24, req.ElapsedHours);
        Assert.Equal("InProgress", req.CurrentState);
        Assert.Equal(18.0, req.StateAgeHours, 6);
        Assert.Equal(18.0, req.InProgressHours, 6);
        Assert.Equal(0.0, req.InReviewHours, 6);
        Assert.Equal(0, req.ReviewCount);
        Assert.Equal(0, req.ReworkCount);
    }

    [Fact]
    public void Extract_handles_explicit_requested_checkpoint_and_rejects_unsupported_or_future_checkpoints()
    {
        var (task, snapshot, activities) = CreateBaselineTask();
        var t0 = snapshot.CreatedAtUtc;
        activities.Add(new TaskActivity
        {
            Id = 2, TaskRequestId = task.Id, ActorUserId = 1,
            ActivityType = TaskActivityType.WorkStarted,
            FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress,
            CreatedAt = t0.AddHours(6)
        });

        var validExplicit = _extractor.Extract(task, snapshot, activities, t0.AddHours(50), requestedCheckpointHours: 24);
        Assert.True(validExplicit.IsEligible);
        Assert.Equal(24, validExplicit.SnapshotRequest!.ElapsedHours);
        Assert.True(validExplicit.Checkpoint!.IsHistoricalCheckpoint);
        Assert.Equal(26.0, validExplicit.Checkpoint.CheckpointLagHours, 6);

        var unsupported = _extractor.Extract(task, snapshot, activities, t0.AddHours(50), requestedCheckpointHours: 36);
        Assert.False(unsupported.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.UnsupportedCheckpoint, unsupported.FailureReason);

        var futureCheckpoint = _extractor.Extract(task, snapshot, activities, t0.AddHours(50), requestedCheckpointHours: 72);
        Assert.False(futureCheckpoint.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.UnsupportedCheckpoint, futureCheckpoint.FailureReason);
    }

    [Fact]
    public void Extract_handles_responsibility_reset_from_in_progress_to_pending()
    {
        var (task, snapshot, activities) = CreateBaselineTask();
        var t0 = snapshot.CreatedAtUtc;

        activities.AddRange(
        [
            new TaskActivity
            {
                Id = 2, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.WorkStarted,
                FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress,
                CreatedAt = t0.AddHours(2)
            },
            new TaskActivity
            {
                Id = 3, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.ResponsibilityReset,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.Pending,
                CreatedAt = t0.AddHours(10)
            }
        ]);

        var result = _extractor.Extract(task, snapshot, activities, t0.AddHours(24));

        Assert.True(result.IsEligible);
        var req = result.SnapshotRequest!;
        Assert.Equal("Pending", req.CurrentState);
        Assert.Equal(14.0, req.StateAgeHours, 6);
        Assert.Equal(8.0, req.InProgressHours, 6);
        Assert.Equal(0.0, req.InReviewHours, 6);
    }

    [Fact]
    public void Extract_rejects_out_of_scope_and_invalid_cases()
    {
        var (task, snapshot, activities) = CreateBaselineTask();
        var t0 = snapshot.CreatedAtUtc;

        // 1. Missing snapshot
        var missingSnapshot = _extractor.Extract(task, null, activities, t0);
        Assert.False(missingSnapshot.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.MissingInitialSnapshot, missingSnapshot.FailureReason);

        // 2. Soft-deleted task
        task.Activity = false;
        var deleted = _extractor.Extract(task, snapshot, activities, t0);
        Assert.False(deleted.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.TaskDeleted, deleted.FailureReason);
        task.Activity = true;

        // 3. Missing initial deadline
        var noDeadlineSnapshot = new TaskPlanningSnapshot
        {
            Id = 2, TaskRequestId = task.Id, CreatedAtUtc = t0,
            InitialUtcOffsetMinutes = 0, InitialPriority = TaskPriority.Medium,
            InitialDueDate = null, OriginalDueAtUtc = null,
            InitialAssignmentState = TaskInitialAssignmentState.Unassigned,
            IsWorkspaceTask = false, InitialVisibility = TaskVisibility.Private,
            InitialTitleLength = 10, InitialDescriptionLength = 0
        };
        var noDeadline = _extractor.Extract(task, noDeadlineSnapshot, activities, t0);
        Assert.False(noDeadline.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.MissingOrInvalidInitialDeadline, noDeadline.FailureReason);

        // 4. Completed task
        task.Status = TaskStatus.Completed;
        var completed = _extractor.Extract(task, snapshot, activities, t0.AddHours(24));
        Assert.False(completed.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.TaskAlreadyClosed, completed.FailureReason);
        task.Status = TaskStatus.Pending;

        // 5. Reopened task
        var reopenedActivities = new List<TaskActivity>(activities)
        {
            new()
            {
                Id = 99, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.TaskReopened,
                FromStatus = TaskStatus.Completed, ToStatus = TaskStatus.Pending,
                CreatedAt = t0.AddHours(10)
            }
        };
        var reopened = _extractor.Extract(task, snapshot, reopenedActivities, t0.AddHours(24));
        Assert.False(reopened.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.TaskReopened, reopened.FailureReason);

        // 6. Evaluation before creation
        var beforeCreation = _extractor.Extract(task, snapshot, activities, t0.AddMinutes(-5));
        Assert.False(beforeCreation.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.InvalidEvaluationTime, beforeCreation.FailureReason);

        // 7. Missing TaskCreated event
        var missingCreated = _extractor.Extract(task, snapshot, [], t0.AddHours(24));
        Assert.False(missingCreated.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory, missingCreated.FailureReason);

        // 8. Inconsistent state transition (ChangesRequested without SubmissionCreated)
        var inconsistentActivities = new List<TaskActivity>(activities)
        {
            new()
            {
                Id = 2, TaskRequestId = task.Id, ActorUserId = 1,
                ActivityType = TaskActivityType.WorkStarted,
                FromStatus = TaskStatus.Pending, ToStatus = TaskStatus.InProgress,
                CreatedAt = t0.AddHours(2)
            },
            new()
            {
                Id = 3, TaskRequestId = task.Id, ActorUserId = 2,
                ActivityType = TaskActivityType.ChangesRequested,
                FromStatus = TaskStatus.InProgress, ToStatus = TaskStatus.InProgress,
                CreatedAt = t0.AddHours(4)
            }
        };
        var inconsistent = _extractor.Extract(task, snapshot, inconsistentActivities, t0.AddHours(24));
        Assert.False(inconsistent.IsEligible);
        Assert.Equal(TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory, inconsistent.FailureReason);
    }
}
