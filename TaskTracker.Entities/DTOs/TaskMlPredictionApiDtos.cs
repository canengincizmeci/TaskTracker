namespace TaskTracker.Entities.DTOs;

public sealed record MlInferenceConsentStatusDto(
    string Scope,
    bool Granted,
    string? PolicyVersion,
    string CurrentPolicyVersion,
    DateTime? UpdatedAtUtc,
    string ExperimentalModelNotice);

public sealed class UpdateMlInferenceConsentDto
{
    public bool? Granted { get; set; }
    public string? PolicyVersion { get; set; }
    public string? Source { get; set; }
}

public sealed class TaskExperimentalPredictionResponseDto
{
    public int TaskId { get; init; }
    public string ModelTrainingData { get; init; } = "synthetic";
    public bool Experimental { get; init; } = true;
    public bool RealWorldValidated { get; init; } = false;
    public string InputSource { get; init; } = "provided_snapshot";
    public string ConsentPolicyVersion { get; init; } = string.Empty;
    public string ExperimentalNotice { get; init; } = string.Empty;
    public TaskMlCheckpointMetadataDto Checkpoint { get; init; } = null!;
    public TaskMlDelayRiskDto DelayRiskAtCreation { get; init; } = null!;
    public TaskMlRemainingTimeDto RemainingTime { get; init; } = null!;
}
