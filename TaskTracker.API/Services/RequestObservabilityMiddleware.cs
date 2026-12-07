using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Controllers;
using TaskTracker.Bussiness.Abstract;

namespace TaskTracker.API.Services;

public sealed class RequestObservabilityMiddleware(
    RequestDelegate next,
    ILogger<RequestObservabilityMiddleware> logger)
{
    public const string CorrelationHeader = "X-Correlation-Id";
    private static readonly Meter ApiMeter = new("TaskTracker.API.Observability", "1.0.0");
    private static readonly Counter<long> RequestCounter = ApiMeter.CreateCounter<long>("api_requests_total");
    private static readonly Histogram<double> RequestDurationMs = ApiMeter.CreateHistogram<double>("api_request_duration_ms");

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[CorrelationHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > 64)
            correlationId = Guid.NewGuid().ToString("N");

        context.TraceIdentifier = correlationId;
        context.Response.Headers[CorrelationHeader] = correlationId;

        var start = Stopwatch.GetTimestamp();
        var unhandledError = false;
        try
        {
            await next(context);
        }
        catch
        {
            unhandledError = true;
            throw;
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var statusCode = unhandledError && context.Response.StatusCode < 500 ? 500 : context.Response.StatusCode;
            var endpoint = context.GetEndpoint()?.DisplayName ?? context.Request.Path.Value ?? "/";

            RequestCounter.Add(1,
                new KeyValuePair<string, object?>("method", context.Request.Method),
                new KeyValuePair<string, object?>("status", statusCode));
            RequestDurationMs.Record(elapsedMs,
                new KeyValuePair<string, object?>("method", context.Request.Method),
                new KeyValuePair<string, object?>("status", statusCode));

            logger.LogInformation(
                "HTTP {Method} {Endpoint} responded {StatusCode} in {DurationMs:F2} ms (CorrelationId={CorrelationId})",
                context.Request.Method,
                endpoint,
                statusCode,
                elapsedMs,
                correlationId);

            var path = context.Request.Path.Value ?? string.Empty;
            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("/api/ProductAnalytics/events", StringComparison.OrdinalIgnoreCase))
            {
                var analytics = context.RequestServices.GetService<IProductAnalyticsService>();
                if (analytics is not null)
                {
                    var actionDesc = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
                    var endpointCategory = actionDesc is not null
                        ? $"{actionDesc.ControllerName}.{actionDesc.ActionName}"
                        : "api_route";
                    if (endpointCategory.Length > 128)
                        endpointCategory = endpointCategory[..128];

                    var eventType = statusCode == 400
                        ? "validation_failed"
                        : statusCode >= 500
                            ? "api_request_failed"
                            : "api_request_completed";

                    var props = new Dictionary<string, string?>
                    {
                        ["endpointCategory"] = endpointCategory,
                        ["httpMethod"] = context.Request.Method,
                        ["statusCode"] = statusCode.ToString(CultureInfo.InvariantCulture),
                        ["durationMs"] = Math.Round(elapsedMs, 2).ToString(CultureInfo.InvariantCulture)
                    };
                    if (statusCode == 400)
                        props["validationCategory"] = endpointCategory;
                    else if (statusCode >= 500)
                        props["errorCategory"] = "http_5xx";

                    int? actorUserId = int.TryParse(
                        context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
                        out var uid)
                        ? uid
                        : null;

                    await analytics.EmitAuthoritativeAsync(
                        eventType,
                        actorUserId,
                        correlationId,
                        props,
                        CancellationToken.None);
                }
            }
        }
    }
}
