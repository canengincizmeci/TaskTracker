using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Tests;

public class MlPredictionHttpClientTests
{
    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequest = request;
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return await handler(request, cancellationToken);
        }
    }

    private static TaskMlSnapshotRequestDto CreateExampleRequest() => new()
    {
        InitialPlannedDurationHours = 72.0,
        InitialPriorityLevel = 2,
        CreatedHourLocal = 10,
        IsWorkspaceTask = 1,
        InitialTitleLength = 34,
        InitialDescriptionLength = 180,
        CreatedDayOfWeek = 1,
        InitialAssignmentState = "SelfAssigned",
        InitialVisibility = "Shared",
        ElapsedHours = 24,
        CurrentState = "InProgress",
        StateAgeHours = 18.0,
        InProgressHours = 18.0,
        InReviewHours = 0.0,
        ReworkCount = 0,
        ReviewCount = 0
    };

    private static string CreateValidPredictionJson(
        string modelTrainingData = "synthetic",
        bool experimental = true,
        bool realWorldValidated = false,
        string inputSource = "provided_snapshot",
        string clfModel = "random_forest",
        double score = 0.5319096467332711,
        double threshold = 0.5,
        bool predictedLate = true,
        string clfSha = "abc123clf",
        string regModel = "svr",
        int elapsedHours = 24,
        double remainingHours = 49.886650600782204,
        string regSha = "def456reg")
    {
        return JsonSerializer.Serialize(new
        {
            model_training_data = modelTrainingData,
            experimental,
            real_world_validated = realWorldValidated,
            delay_risk_at_creation = new
            {
                model = clfModel,
                score,
                threshold,
                predicted_late = predictedLate,
                model_sha256 = clfSha
            },
            remaining_time = new
            {
                model = regModel,
                elapsed_hours = elapsedHours,
                estimated_remaining_hours = remainingHours,
                model_sha256 = regSha
            },
            input_source = inputSource
        });
    }

    private static MlPredictionHttpClient CreateClient(
        StubHttpMessageHandler handler,
        bool enabled = true,
        string baseUrl = "http://127.0.0.1:8001",
        int timeoutSeconds = 5)
    {
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = string.IsNullOrWhiteSpace(baseUrl) ? null : new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };

        var options = Options.Create(new MlPredictionOptions
        {
            Enabled = enabled,
            BaseUrl = baseUrl,
            TimeoutSeconds = timeoutSeconds
        });

        return new MlPredictionHttpClient(httpClient, options, NullLogger<MlPredictionHttpClient>.Instance);
    }

    [Fact]
    public async Task PredictAsync_serializes_exact_16_snake_case_features_and_deserializes_valid_response()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(CreateValidPredictionJson(), Encoding.UTF8, "application/json")
            }));

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest());

        Assert.True(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.None, result.FailureKind);
        Assert.NotNull(result.Data);

        Assert.Equal("synthetic", result.Data!.ModelTrainingData);
        Assert.True(result.Data.Experimental);
        Assert.False(result.Data.RealWorldValidated);
        Assert.Equal("provided_snapshot", result.Data.InputSource);
        Assert.Equal("random_forest", result.Data.DelayRiskAtCreation.Model);
        Assert.Equal(0.5319096467332711, result.Data.DelayRiskAtCreation.Score, 12);
        Assert.Equal(0.5, result.Data.DelayRiskAtCreation.Threshold);
        Assert.True(result.Data.DelayRiskAtCreation.PredictedLate);
        Assert.Equal("svr", result.Data.RemainingTime.Model);
        Assert.Equal(24, result.Data.RemainingTime.ElapsedHours);
        Assert.Equal(49.886650600782204, result.Data.RemainingTime.EstimatedRemainingHours, 12);

        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("http://127.0.0.1:8001/predict", handler.LastRequest.RequestUri!.ToString());

        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
        var expectedKeys = new HashSet<string>
        {
            "initial_planned_duration_hours",
            "initial_priority_level",
            "created_hour_local",
            "is_workspace_task",
            "initial_title_length",
            "initial_description_length",
            "created_day_of_week",
            "initial_assignment_state",
            "initial_visibility",
            "elapsed_hours",
            "current_state",
            "state_age_hours",
            "in_progress_hours",
            "in_review_hours",
            "rework_count",
            "review_count"
        };
        Assert.Equal(expectedKeys, keys);
    }

    [Fact]
    public async Task GetHealthAsync_deserializes_valid_health_response_and_provenance()
    {
        var json = JsonSerializer.Serialize(new
        {
            status = "ready",
            model_training_data = "synthetic",
            experimental = true,
            real_world_validated = false,
            models = new
            {
                classification = new { name = "random_forest", sha256 = "clf-hash" },
                regression = new { name = "svr", sha256 = "reg-hash" }
            }
        });

        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var client = CreateClient(handler);
        var result = await client.GetHealthAsync();

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal("ready", result.Data!.Status);
        Assert.Equal("synthetic", result.Data.ModelTrainingData);
        Assert.True(result.Data.Experimental);
        Assert.False(result.Data.RealWorldValidated);
        Assert.Equal("random_forest", result.Data.Models.Classification.Name);
        Assert.Equal("svr", result.Data.Models.Regression.Name);
    }

    [Theory]
    [InlineData("real_world", true, false, "provided_snapshot")]
    [InlineData("synthetic", false, false, "provided_snapshot")]
    [InlineData("synthetic", true, true, "provided_snapshot")]
    [InlineData("synthetic", true, false, "synthetic_example")]
    public async Task PredictAsync_rejects_response_when_provenance_is_invalid(
        string trainingData,
        bool experimental,
        bool realWorldValidated,
        string inputSource)
    {
        var json = CreateValidPredictionJson(
            modelTrainingData: trainingData,
            experimental: experimental,
            realWorldValidated: realWorldValidated,
            inputSource: inputSource);

        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.InvalidResponse, result.FailureKind);
    }

    [Theory]
    [InlineData(-0.01, 0.5, false, 10.0, 24, "random_forest", "svr", "abc", "def")]
    [InlineData(1.01, 0.5, true, 10.0, 24, "random_forest", "svr", "abc", "def")]
    [InlineData(0.60, 0.5, false, 10.0, 24, "random_forest", "svr", "abc", "def")]
    [InlineData(0.60, 0.7, true, 10.0, 24, "random_forest", "svr", "abc", "def")]
    [InlineData(0.60, 0.5, true, -1.0, 24, "random_forest", "svr", "abc", "def")]
    [InlineData(0.60, 0.5, true, 10.0, 48, "random_forest", "svr", "abc", "def")]
    [InlineData(0.60, 0.5, true, 10.0, 24, "xgboost", "svr", "abc", "def")]
    [InlineData(0.60, 0.5, true, 10.0, 24, "random_forest", "gbr", "abc", "def")]
    [InlineData(0.60, 0.5, true, 10.0, 24, "random_forest", "svr", "", "def")]
    [InlineData(0.60, 0.5, true, 10.0, 24, "random_forest", "svr", "abc", "")]
    public async Task PredictAsync_rejects_invalid_model_outputs(
        double score,
        double threshold,
        bool predictedLate,
        double remainingHours,
        int elapsedHours,
        string clfModel,
        string regModel,
        string clfSha,
        string regSha)
    {
        var json = CreateValidPredictionJson(
            score: score,
            threshold: threshold,
            predictedLate: predictedLate,
            remainingHours: remainingHours,
            elapsedHours: elapsedHours,
            clfModel: clfModel,
            regModel: regModel,
            clfSha: clfSha,
            regSha: regSha);

        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.InvalidResponse, result.FailureKind);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, 422)]
    [InlineData(HttpStatusCode.InternalServerError, 500)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 503)]
    public async Task PredictAsync_handles_http_error_status_codes(HttpStatusCode statusCode, int expectedCode)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("{\"detail\":\"error\"}", Encoding.UTF8, "application/json")
            }));

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.HttpError, result.FailureKind);
        Assert.Equal(expectedCode, result.StatusCode);
    }

    [Fact]
    public async Task PredictAsync_handles_connection_errors_without_throwing()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Connection refused"));

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.ConnectionError, result.FailureKind);
    }

    [Fact]
    public async Task PredictAsync_handles_timeout_distinct_from_caller_cancellation()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("Simulated HttpClient timeout"));

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest(), CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.Timeout, result.FailureKind);
    }

    [Fact]
    public async Task PredictAsync_handles_caller_cancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var handler = new StubHttpMessageHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var client = CreateClient(handler);
        var result = await client.PredictAsync(CreateExampleRequest(), cts.Token);

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.Cancelled, result.FailureKind);
    }

    [Fact]
    public async Task PredictAsync_returns_disabled_without_sending_http_request_when_disabled()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        var client = CreateClient(handler, enabled: false);
        var result = await client.PredictAsync(CreateExampleRequest());

        Assert.False(result.IsSuccess);
        Assert.Equal(MlClientFailureKind.Disabled, result.FailureKind);
        Assert.Equal(0, handler.CallCount);
    }
}
