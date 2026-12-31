using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.API.Services;

public sealed class MlPredictionHttpClient(
    HttpClient httpClient,
    IOptions<MlPredictionOptions> options,
    ILogger<MlPredictionHttpClient> logger) : IMlPredictionClient
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly MlPredictionOptions _options = options.Value;

    public async Task<MlClientResult<MlServiceHealthResponseDto>> GetHealthAsync(CancellationToken ct = default)
    {
        if (!_options.Enabled)
        {
            return MlClientResult<MlServiceHealthResponseDto>.Fail(
                MlClientFailureKind.Disabled,
                "ML prediction integration is disabled by configuration.");
        }

        if (!TryEnsureBaseAddress(out var configError))
        {
            return MlClientResult<MlServiceHealthResponseDto>.Fail(
                MlClientFailureKind.ConfigurationError,
                configError!);
        }

        try
        {
            using var response = await httpClient.GetAsync("health", ct);
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                logger.LogWarning("ML service health check returned HTTP {StatusCode}.", statusCode);
                return MlClientResult<MlServiceHealthResponseDto>.Fail(
                    MlClientFailureKind.HttpError,
                    $"ML service health check returned HTTP {statusCode}.",
                    statusCode);
            }

            var payload = await response.Content.ReadFromJsonAsync<MlServiceHealthResponseDto>(SerializerOptions, ct);
            if (payload is null)
            {
                return MlClientResult<MlServiceHealthResponseDto>.Fail(
                    MlClientFailureKind.InvalidResponse,
                    "ML service health check returned an empty response.");
            }

            var validationError = ValidateHealthResponse(payload);
            if (validationError is not null)
            {
                logger.LogWarning("ML service health response failed validation: {Reason}", validationError);
                return MlClientResult<MlServiceHealthResponseDto>.Fail(
                    MlClientFailureKind.InvalidResponse,
                    validationError);
            }

            return MlClientResult<MlServiceHealthResponseDto>.Ok(payload);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return MlClientResult<MlServiceHealthResponseDto>.Fail(
                MlClientFailureKind.Cancelled,
                "ML service health check was cancelled.");
        }
        catch (OperationCanceledException ex)
        {
            logger.LogWarning(ex, "ML service health check timed out.");
            return MlClientResult<MlServiceHealthResponseDto>.Fail(
                MlClientFailureKind.Timeout,
                "ML service health check timed out.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "ML service health check failed due to a connection error.");
            return MlClientResult<MlServiceHealthResponseDto>.Fail(
                MlClientFailureKind.ConnectionError,
                $"Unable to reach ML service: {ex.Message}");
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "ML service health check returned malformed JSON.");
            return MlClientResult<MlServiceHealthResponseDto>.Fail(
                MlClientFailureKind.InvalidResponse,
                "ML service health check returned malformed JSON.");
        }
    }

    public async Task<MlClientResult<TaskMlPredictionResponseDto>> PredictAsync(
        TaskMlSnapshotRequestDto snapshot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!_options.Enabled)
        {
            return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.Disabled,
                "ML prediction integration is disabled by configuration.");
        }

        if (!TryEnsureBaseAddress(out var configError))
        {
            return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.ConfigurationError,
                configError!);
        }

        try
        {
            using var content = JsonContent.Create(snapshot, options: SerializerOptions);
            using var response = await httpClient.PostAsync("predict", content, ct);
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                logger.LogWarning("ML prediction request returned HTTP {StatusCode}.", statusCode);
                return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                    MlClientFailureKind.HttpError,
                    $"ML prediction service returned HTTP {statusCode}.",
                    statusCode);
            }

            var payload = await response.Content.ReadFromJsonAsync<TaskMlPredictionResponseDto>(SerializerOptions, ct);
            if (payload is null)
            {
                return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                    MlClientFailureKind.InvalidResponse,
                    "ML prediction service returned an empty response.");
            }

            var validationError = ValidatePredictionResponse(payload, snapshot.ElapsedHours);
            if (validationError is not null)
            {
                logger.LogWarning("ML prediction response failed validation: {Reason}", validationError);
                return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                    MlClientFailureKind.InvalidResponse,
                    validationError);
            }

            return MlClientResult<TaskMlPredictionResponseDto>.Ok(payload);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.Cancelled,
                "ML prediction request was cancelled.");
        }
        catch (OperationCanceledException ex)
        {
            logger.LogWarning(ex, "ML prediction request timed out.");
            return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.Timeout,
                "ML prediction request timed out.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "ML prediction request failed due to a connection error.");
            return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.ConnectionError,
                $"Unable to reach ML prediction service: {ex.Message}");
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "ML prediction service returned malformed JSON.");
            return MlClientResult<TaskMlPredictionResponseDto>.Fail(
                MlClientFailureKind.InvalidResponse,
                "ML prediction service returned malformed JSON.");
        }
    }

    private bool TryEnsureBaseAddress(out string? error)
    {
        if (httpClient.BaseAddress is not null)
        {
            error = null;
            return true;
        }

        if (TryNormalizeBaseUri(_options.BaseUrl, out var baseUri))
        {
            httpClient.BaseAddress = baseUri;
            error = null;
            return true;
        }

        error = "MlPrediction:BaseUrl must be a valid absolute HTTP or HTTPS URI.";
        return false;
    }

    internal static bool TryNormalizeBaseUri(string? rawBaseUrl, out Uri? normalizedUri)
    {
        if (!string.IsNullOrWhiteSpace(rawBaseUrl) &&
            Uri.TryCreate(rawBaseUrl.Trim(), UriKind.Absolute, out var parsed) &&
            (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            var withTrailingSlash = parsed.AbsoluteUri.EndsWith('/')
                ? parsed.AbsoluteUri
                : parsed.AbsoluteUri + "/";
            normalizedUri = new Uri(withTrailingSlash, UriKind.Absolute);
            return true;
        }

        normalizedUri = null;
        return false;
    }

    private static string? ValidateHealthResponse(MlServiceHealthResponseDto payload)
    {
        if (!string.Equals(payload.Status, "ready", StringComparison.Ordinal))
            return "ML health status must be 'ready'.";

        if (!string.Equals(payload.ModelTrainingData, "synthetic", StringComparison.Ordinal))
            return "ML health provenance model_training_data must be 'synthetic'.";

        if (!payload.Experimental)
            return "ML health provenance experimental must be true.";

        if (payload.RealWorldValidated)
            return "ML health provenance real_world_validated must be false.";

        if (payload.Models?.Classification is null ||
            !string.Equals(payload.Models.Classification.Name, "random_forest", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(payload.Models.Classification.Sha256))
            return "ML health classification model metadata is invalid.";

        if (payload.Models.Regression is null ||
            !string.Equals(payload.Models.Regression.Name, "svr", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(payload.Models.Regression.Sha256))
            return "ML health regression model metadata is invalid.";

        return null;
    }

    private static string? ValidatePredictionResponse(TaskMlPredictionResponseDto payload, int expectedElapsedHours)
    {
        if (!string.Equals(payload.ModelTrainingData, "synthetic", StringComparison.Ordinal))
            return "ML prediction provenance model_training_data must be 'synthetic'.";

        if (!payload.Experimental)
            return "ML prediction provenance experimental must be true.";

        if (payload.RealWorldValidated)
            return "ML prediction provenance real_world_validated must be false.";

        if (!string.Equals(payload.InputSource, "provided_snapshot", StringComparison.Ordinal))
            return "ML prediction input_source must be 'provided_snapshot'.";

        var delayRisk = payload.DelayRiskAtCreation;
        if (delayRisk is null)
            return "ML prediction response is missing delay_risk_at_creation.";

        if (!string.Equals(delayRisk.Model, "random_forest", StringComparison.Ordinal))
            return "Unexpected classification model identifier.";

        if (!double.IsFinite(delayRisk.Score) || delayRisk.Score < 0.0 || delayRisk.Score > 1.0)
            return "Delay risk score must be finite and within [0, 1].";

        if (!delayRisk.Threshold.Equals(0.5))
            return "Delay risk decision threshold must be 0.5.";

        if (delayRisk.PredictedLate != (delayRisk.Score >= 0.5))
            return "Delay risk predicted_late does not match score >= 0.5.";

        if (string.IsNullOrWhiteSpace(delayRisk.ModelSha256))
            return "Delay risk model_sha256 is required.";

        var remainingTime = payload.RemainingTime;
        if (remainingTime is null)
            return "ML prediction response is missing remaining_time.";

        if (!string.Equals(remainingTime.Model, "svr", StringComparison.Ordinal))
            return "Unexpected regression model identifier.";

        if (remainingTime.ElapsedHours != expectedElapsedHours)
            return "Remaining time elapsed_hours does not match the requested checkpoint.";

        if (!double.IsFinite(remainingTime.EstimatedRemainingHours) || remainingTime.EstimatedRemainingHours < 0.0)
            return "Estimated remaining hours must be finite and non-negative.";

        if (string.IsNullOrWhiteSpace(remainingTime.ModelSha256))
            return "Remaining time model_sha256 is required.";

        return null;
    }
}
