using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Abstract;

public enum MlClientFailureKind
{
    None = 0,
    Disabled = 1,
    ConfigurationError = 2,
    Timeout = 3,
    Cancelled = 4,
    ConnectionError = 5,
    HttpError = 6,
    InvalidResponse = 7,
    ValidationError = 8
}

public sealed record MlClientResult<T>
{
    public bool IsSuccess { get; init; }
    public T? Data { get; init; }
    public MlClientFailureKind FailureKind { get; init; }
    public string? ErrorMessage { get; init; }
    public int? StatusCode { get; init; }

    public static MlClientResult<T> Ok(T data) => new()
    {
        IsSuccess = true,
        Data = data,
        FailureKind = MlClientFailureKind.None
    };

    public static MlClientResult<T> Fail(
        MlClientFailureKind failureKind,
        string errorMessage,
        int? statusCode = null) => new()
    {
        IsSuccess = false,
        FailureKind = failureKind,
        ErrorMessage = errorMessage,
        StatusCode = statusCode
    };
}

public interface IMlPredictionClient
{
    Task<MlClientResult<MlServiceHealthResponseDto>> GetHealthAsync(CancellationToken ct = default);
    Task<MlClientResult<TaskMlPredictionResponseDto>> PredictAsync(TaskMlSnapshotRequestDto snapshot, CancellationToken ct = default);
}
