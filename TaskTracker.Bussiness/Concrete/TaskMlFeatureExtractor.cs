using TaskTracker.Bussiness.Abstract;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Enums;
using TaskTracker.Entities.DTOs;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Bussiness.Concrete;

public sealed class TaskMlFeatureExtractor : ITaskMlFeatureExtractor
{
    public static readonly int[] Checkpoints = [0, 24, 48, 72, 168, 336];
    private const double DurationTolerance = 1e-6;

    public IReadOnlyList<int> SupportedCheckpoints => Checkpoints;

    public TaskMlFeatureExtractionResult Extract(
        TaskRequest task,
        TaskPlanningSnapshot? snapshot,
        IReadOnlyList<TaskActivity> activities,
        DateTime evaluatedAtUtc,
        int? requestedCheckpointHours = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(activities);

        if (snapshot is null)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.MissingInitialSnapshot,
                "missing_initial_snapshot",
                "Task lacks an immutable TaskPlanningSnapshot; initial features are never fabricated from mutable task fields.");
        }

        if (!task.Activity ||
            task.DeletedAt.HasValue ||
            activities.Any(a => a.ActivityType == TaskActivityType.TaskDeleted))
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.TaskDeleted,
                "task_deleted",
                "Deleted tasks are excluded from prediction.");
        }

        if (activities.Any(a => a.ActivityType == TaskActivityType.TaskReopened))
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.TaskReopened,
                "task_reopened",
                "Reopened multi-cycle tasks are outside the single-cycle model training distribution.");
        }

        if (task.Status is TaskStatus.Completed or TaskStatus.Cancelled ||
            activities.Any(a => a.ActivityType == TaskActivityType.TaskCancelled))
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.TaskAlreadyClosed,
                "task_already_closed",
                "Completed or cancelled tasks are outside the open-task prediction scope.");
        }

        var createdAtUtc = AsUtc(snapshot.CreatedAtUtc);

        if (!snapshot.InitialDueDate.HasValue || !snapshot.OriginalDueAtUtc.HasValue)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.MissingOrInvalidInitialDeadline,
                "missing_or_invalid_initial_deadline",
                "Task lacks an initial due date in TaskPlanningSnapshot.");
        }

        var originalDueAtUtc = AsUtc(snapshot.OriginalDueAtUtc.Value);
        var initialPlannedDurationHours = (originalDueAtUtc - createdAtUtc).TotalHours;
        if (!double.IsFinite(initialPlannedDurationHours) || initialPlannedDurationHours <= 0)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.MissingOrInvalidInitialDeadline,
                "missing_or_invalid_initial_deadline",
                "Initial planned duration must be strictly positive.");
        }

        if (snapshot.InitialUtcOffsetMinutes is < -720 or > 840 ||
            !Enum.IsDefined(snapshot.InitialPriority) ||
            !Enum.IsDefined(snapshot.InitialAssignmentState) ||
            !Enum.IsDefined(snapshot.InitialVisibility) ||
            snapshot.InitialTitleLength < 1 ||
            snapshot.InitialDescriptionLength < 0)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InvalidInitialSnapshot,
                "invalid_initial_snapshot",
                "TaskPlanningSnapshot contains invalid or out-of-range initial feature values.");
        }

        var asOfUtc = AsUtc(evaluatedAtUtc);
        if (asOfUtc < createdAtUtc)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InvalidEvaluationTime,
                "invalid_evaluation_time",
                "Evaluation timestamp cannot precede task creation.");
        }

        int checkpointHours;
        if (requestedCheckpointHours.HasValue)
        {
            if (!Checkpoints.Contains(requestedCheckpointHours.Value))
            {
                return Fail(
                    TaskMlFeatureExtractionFailureReason.UnsupportedCheckpoint,
                    "unsupported_checkpoint",
                    $"Requested checkpoint {requestedCheckpointHours.Value}h is not among supported checkpoints: [{string.Join(", ", Checkpoints)}].");
            }

            if (createdAtUtc.AddHours(requestedCheckpointHours.Value) > asOfUtc)
            {
                return Fail(
                    TaskMlFeatureExtractionFailureReason.UnsupportedCheckpoint,
                    "unsupported_checkpoint",
                    $"Requested checkpoint {requestedCheckpointHours.Value}h is in the future relative to the evaluation timestamp.");
            }

            checkpointHours = requestedCheckpointHours.Value;
        }
        else
        {
            checkpointHours = Checkpoints
                .Where(c => createdAtUtc.AddHours(c) <= asOfUtc)
                .Max();
        }

        var checkpointAtUtc = createdAtUtc.AddHours(checkpointHours);
        var actualElapsedHours = (asOfUtc - createdAtUtc).TotalHours;
        var checkpointLagHours = (asOfUtc - checkpointAtUtc).TotalHours;
        var isHistoricalCheckpoint = checkpointAtUtc < asOfUtc;

        var ordered = activities
            .OrderBy(a => AsUtc(a.CreatedAt))
            .ThenBy(a => a.Id)
            .ToList();

        var createdEvents = ordered.Where(a => a.ActivityType == TaskActivityType.TaskCreated).ToList();
        if (createdEvents.Count != 1)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "Task history must contain exactly one TaskCreated event.");
        }

        var createdEventAtUtc = AsUtc(createdEvents[0].CreatedAt);
        if (Math.Abs((createdEventAtUtc - createdAtUtc).TotalSeconds) > 1.0)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "TaskCreated event timestamp does not match TaskPlanningSnapshot.CreatedAtUtc.");
        }

        if (ordered.Any(a => AsUtc(a.CreatedAt) < createdEventAtUtc))
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "Workflow history contains events preceding TaskCreated.");
        }

        // Strict temporal cutoff: never inspect events after checkpointAtUtc.
        var prefix = ordered
            .Where(a => AsUtc(a.CreatedAt) <= checkpointAtUtc)
            .ToList();

        var stateEvents = new List<(DateTime AtUtc, TaskStatus State)>
        {
            (createdAtUtc, TaskStatus.Pending)
        };

        var currentTrackedState = TaskStatus.Pending;
        foreach (var ev in prefix)
        {
            if (!ev.ToStatus.HasValue)
                continue;

            var toState = ev.ToStatus.Value;
            if (toState is not (TaskStatus.Pending or TaskStatus.InProgress or TaskStatus.InReview))
            {
                return Fail(
                    TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                    "inconsistent_workflow_history",
                    $"Unsupported workflow state '{toState}' encountered before or at checkpoint {checkpointHours}h.");
            }

            if (ev.FromStatus.HasValue && ev.FromStatus.Value != currentTrackedState)
            {
                return Fail(
                    TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                    "inconsistent_workflow_history",
                    $"State transition mismatch at activity {ev.Id}: expected FromStatus '{currentTrackedState}', found '{ev.FromStatus.Value}'.");
            }

            var evAtUtc = AsUtc(ev.CreatedAt);
            if (evAtUtc < stateEvents[^1].AtUtc)
            {
                return Fail(
                    TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                    "inconsistent_workflow_history",
                    "Workflow state transitions are not chronologically ordered.");
            }

            stateEvents.Add((evAtUtc, toState));
            currentTrackedState = toState;
        }

        var hours = new Dictionary<TaskStatus, double>
        {
            [TaskStatus.Pending] = 0.0,
            [TaskStatus.InProgress] = 0.0,
            [TaskStatus.InReview] = 0.0
        };

        for (var i = 0; i < stateEvents.Count; i++)
        {
            var end = i + 1 < stateEvents.Count ? stateEvents[i + 1].AtUtc : checkpointAtUtc;
            var duration = (end - stateEvents[i].AtUtc).TotalHours;
            if (duration < 0)
            {
                return Fail(
                    TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                    "inconsistent_workflow_history",
                    "Negative state duration encountered in workflow history.");
            }

            hours[stateEvents[i].State] += duration;
        }

        var totalStateHours = hours[TaskStatus.Pending] + hours[TaskStatus.InProgress] + hours[TaskStatus.InReview];
        if (Math.Abs(totalStateHours - checkpointHours) > DurationTolerance)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "Accumulated state durations do not match checkpoint elapsed hours.");
        }

        var currentState = stateEvents[^1].State;
        var stateAgeHours = (checkpointAtUtc - stateEvents[^1].AtUtc).TotalHours;
        var inProgressHours = hours[TaskStatus.InProgress];
        var inReviewHours = hours[TaskStatus.InReview];
        var reworkCount = prefix.Count(a => a.ActivityType == TaskActivityType.ChangesRequested);
        var reviewCount = prefix.Count(a => a.ActivityType == TaskActivityType.SubmissionCreated);

        if (reworkCount > reviewCount)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "Rework count exceeds review submission count.");
        }

        if (currentState == TaskStatus.InReview && reviewCount == 0)
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "Task is in InReview state without a prior SubmissionCreated event.");
        }

        if (checkpointHours == 0 && (currentState != TaskStatus.Pending || reviewCount != 0 || reworkCount != 0))
        {
            return Fail(
                TaskMlFeatureExtractionFailureReason.InconsistentWorkflowHistory,
                "inconsistent_workflow_history",
                "Checkpoint 0h requires an initial Pending state with zero review and rework counts.");
        }

        var localCreatedAt = createdAtUtc.AddMinutes(snapshot.InitialUtcOffsetMinutes);
        var requestDto = new TaskMlSnapshotRequestDto
        {
            InitialPlannedDurationHours = initialPlannedDurationHours,
            InitialPriorityLevel = PriorityLevel(snapshot.InitialPriority),
            CreatedHourLocal = localCreatedAt.Hour,
            IsWorkspaceTask = snapshot.IsWorkspaceTask ? 1 : 0,
            InitialTitleLength = snapshot.InitialTitleLength,
            InitialDescriptionLength = snapshot.InitialDescriptionLength,
            CreatedDayOfWeek = (int)localCreatedAt.DayOfWeek,
            InitialAssignmentState = snapshot.InitialAssignmentState.ToString(),
            InitialVisibility = snapshot.InitialVisibility.ToString(),
            ElapsedHours = checkpointHours,
            CurrentState = currentState.ToString(),
            StateAgeHours = stateAgeHours,
            InProgressHours = inProgressHours,
            InReviewHours = inReviewHours,
            ReworkCount = reworkCount,
            ReviewCount = reviewCount
        };

        return new TaskMlFeatureExtractionResult
        {
            IsEligible = true,
            FailureReason = TaskMlFeatureExtractionFailureReason.None,
            FailureCode = string.Empty,
            SnapshotRequest = requestDto,
            Checkpoint = new TaskMlCheckpointMetadataDto
            {
                TaskCreatedAtUtc = createdAtUtc,
                EvaluatedAtUtc = asOfUtc,
                ActualElapsedHours = actualElapsedHours,
                CheckpointElapsedHours = checkpointHours,
                CheckpointAtUtc = checkpointAtUtc,
                IsHistoricalCheckpoint = isHistoricalCheckpoint,
                CheckpointLagHours = checkpointLagHours
            }
        };
    }

    private static TaskMlFeatureExtractionResult Fail(
        TaskMlFeatureExtractionFailureReason reason,
        string code,
        string message) => new()
    {
        IsEligible = false,
        FailureReason = reason,
        FailureCode = code,
        Message = message
    };

    private static int PriorityLevel(TaskPriority priority) => priority switch
    {
        TaskPriority.Low => 0,
        TaskPriority.Medium => 1,
        TaskPriority.High => 2,
        TaskPriority.Critical => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "Unsupported TaskPriority.")
    };

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
