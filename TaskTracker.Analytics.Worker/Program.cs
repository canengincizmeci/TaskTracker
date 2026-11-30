using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskTracker.Analytics.Worker;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["AnalyticsWorker:HealthUrl"] ?? "http://127.0.0.1:9187");
builder.Services.AddOptions<WorkerOptions>().BindConfiguration("AnalyticsWorker").ValidateDataAnnotations()
    .Validate(x => x.ProcessingTimeoutSeconds < x.LeaseSeconds, "The processing deadline must be shorter than the lease.")
    .Validate(x => x.BaseRetrySeconds <= x.MaxRetrySeconds, "The retry cap must be at least the base delay.")
    .ValidateOnStart();
builder.Services.AddSingleton(_ => new WorkerConnections(
    builder.Configuration.GetConnectionString("AnalyticsSource") ?? throw new InvalidOperationException("AnalyticsSource is required."),
    builder.Configuration.GetConnectionString("AnalyticsTarget") ?? throw new InvalidOperationException("AnalyticsTarget is required.")));
builder.Services.AddSingleton<OutboxStore>();
builder.Services.AddSingleton<SourceConsent>();
builder.Services.AddSingleton<AnalyticsStore>();
builder.Services.AddSingleton<EventDelivery>();
builder.Services.AddSingleton<WorkerTelemetry>();
builder.Services.AddHostedService<AnalyticsWorker>();
builder.Services.AddHealthChecks().AddCheck<WorkerHealthCheck>("analytics_dependencies");

var app = builder.Build();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.MapGet("/metrics", (WorkerTelemetry telemetry) => Results.Json(telemetry.Snapshot()));
await app.RunAsync();
