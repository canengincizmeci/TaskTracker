using TaskTracker.Core.Utilities.Results;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract;

public enum TaskMlPredictionOutcomeKind
{
    Success = 0,
    InvalidRequest = 1,
    NotFound = 2,
    Forbidden = 3,
    ConsentRequired = 4,
    IneligibleTask = 5,
    ServiceUnavailable = 6,
    UpstreamInvalidResponse = 7
}

public sealed record TaskMlPredictionOutcome
{
    public TaskMlPredictionOutcomeKind Kind { get; init; }
    public TaskExperimentalPredictionResponseDto? Data { get; init; }
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }
    public TaskMlFeatureExtractionFailureReason? FailureReason { get; init; }
    public MlClientFailureKind? ClientFailureKind { get; init; }
    public string? PolicyVersion { get; init; }

    public static TaskMlPredictionOutcome Ok(TaskExperimentalPredictionResponseDto data) => new()
    {
        Kind = TaskMlPredictionOutcomeKind.Success,
        Data = data
    };
}

public interface ITaskMlPredictionService
{
    Task<IDataResult<MlInferenceConsentStatusDto>> GetInferenceConsentAsync(
        int currentUserId,
        CancellationToken ct = default);

    Task<IDataResult<MlInferenceConsentStatusDto>> UpdateInferenceConsentAsync(
        int currentUserId,
        UpdateMlInferenceConsentDto dto,
        CancellationToken ct = default);

    Task<TaskMlPredictionOutcome> PredictTaskAsync(
        int taskId,
        int currentUserId,
        int? checkpointHours = null,
        CancellationToken ct = default);
}
