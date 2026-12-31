namespace TaskTracker.Entities.DTOs;

public enum TaskMlFeatureExtractionFailureReason
{
    None = 0,
    MissingInitialSnapshot = 1,
    TaskDeleted = 2,
    MissingOrInvalidInitialDeadline = 3,
    InvalidInitialSnapshot = 4,
    TaskAlreadyClosed = 5,
    TaskReopened = 6,
    InvalidEvaluationTime = 7,
    UnsupportedCheckpoint = 8,
    InconsistentWorkflowHistory = 9
}

public sealed class TaskMlCheckpointMetadataDto
{
    public DateTime TaskCreatedAtUtc { get; init; }
    public DateTime EvaluatedAtUtc { get; init; }
    public double ActualElapsedHours { get; init; }
    public int CheckpointElapsedHours { get; init; }
    public DateTime CheckpointAtUtc { get; init; }
    public bool IsHistoricalCheckpoint { get; init; }
    public double CheckpointLagHours { get; init; }
}

public sealed class TaskMlFeatureExtractionResult
{
    public bool IsEligible { get; init; }
    public TaskMlFeatureExtractionFailureReason FailureReason { get; init; }
    public string FailureCode { get; init; } = string.Empty;
    public string? Message { get; init; }
    public TaskMlSnapshotRequestDto? SnapshotRequest { get; init; }
    public TaskMlCheckpointMetadataDto? Checkpoint { get; init; }
}
