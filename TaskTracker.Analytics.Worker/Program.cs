using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using TaskTracker.Analytics.Worker;

if (args is ["creation-delay" or "dataset-lineage" or "event-prefix" or "process-projection" or "temporal-features", ..])
{
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, signal) => { signal.Cancel = true; cancellation.Cancel(); };
    Environment.ExitCode = args[0] switch
    {
        "creation-delay" => await CreationDelayCommand.RunAsync(args, cancellation.Token),
        "dataset-lineage" => await DatasetLineageCommand.RunAsync(args, cancellation.Token),
        _ => await EventPrefixCommand.RunAsync(args, cancellation.Token)
    };
    return;
}

var builder = WebApplication.CreateBuilder(args);
if (builder.Configuration["TASKTRACKER_SECRETS_DIRECTORY"] is { Length: > 0 } secrets)
    builder.Configuration.AddKeyPerFile(secrets, optional: false);
builder.WebHost.UseUrls(builder.Configuration["AnalyticsWorker:HealthUrl"] ?? "http://127.0.0.1:9187");
builder.Services.AddOptions<WorkerOptions>().BindConfiguration("AnalyticsWorker").ValidateDataAnnotations()
    .Validate(x => x.ProcessingTimeoutSeconds < x.LeaseSeconds, "The processing deadline must be shorter than the lease.")
    .Validate(x => x.BaseRetrySeconds <= x.MaxRetrySeconds, "The retry cap must be at least the base delay.")
    .Validate(x => x.SourcePoolSize >= x.Concurrency + 3 && x.TargetPoolSize >= x.Concurrency + 2,
        "Connection pools must leave capacity outside the delivery slots.")
    .ValidateOnStart();
builder.Services.AddOptions<HostOptions>().Configure<IOptions<WorkerOptions>>((host, worker) =>
    host.ShutdownTimeout = TimeSpan.FromSeconds(worker.Value.ShutdownGraceSeconds + 6));
builder.Services.AddSingleton(services => new WorkerConnections(
    builder.Configuration.GetConnectionString("AnalyticsSource") ?? throw new InvalidOperationException("AnalyticsSource is required."),
    builder.Configuration.GetConnectionString("AnalyticsTarget") ?? throw new InvalidOperationException("AnalyticsTarget is required."),
    services.GetRequiredService<IOptions<WorkerOptions>>().Value));
builder.Services.AddSingleton<OutboxStore>();
builder.Services.AddSingleton<SourceConsent>();
builder.Services.AddSingleton<AnalyticsStore>();
builder.Services.AddSingleton<EventDelivery>();
builder.Services.AddSingleton<WorkerTelemetry>();
builder.Services.AddHostedService<AnalyticsWorker>();
builder.Services.AddHealthChecks().AddCheck<WorkerHealthCheck>("analytics_dependencies");

var app = builder.Build();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(new
    {
        Status = report.Status.ToString(),
        Dependencies = report.Entries["analytics_dependencies"].Data
    })
});
app.MapGet("/metrics", (WorkerTelemetry telemetry) => Results.Json(telemetry.Snapshot()));
await app.RunAsync();
