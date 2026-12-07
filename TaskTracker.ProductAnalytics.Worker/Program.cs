using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskTracker.Core.DataAccess;
using TaskTracker.Messaging;
using TaskTracker.ProductAnalytics.Worker;
using TaskTracker.ProductAnalytics.Worker.Data;

var migrateOnly = args.Contains("--migrate", StringComparer.OrdinalIgnoreCase);

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
if (config["TASKTRACKER_SECRETS_DIRECTORY"] is { Length: > 0 } secretsPath)
    config.AddKeyPerFile(secretsPath, optional: false);

var workerOptions = config.GetSection(ProductAnalyticsWorkerOptions.SectionName).Get<ProductAnalyticsWorkerOptions>() ?? new();
builder.WebHost.UseUrls(workerOptions.HealthUrl);

var targetDb = config.GetConnectionString("ProductAnalyticsPostgreSql");
if (string.IsNullOrWhiteSpace(targetDb))
    throw new InvalidOperationException("ProductAnalytics.Worker requires ConnectionStrings:ProductAnalyticsPostgreSql.");

var targetDataSource = NpgsqlDataSource.Create(targetDb);
builder.Services.AddSingleton(targetDataSource);
builder.Services.AddDbContextFactory<ProductAnalyticsDbContext>(options =>
    options.UseNpgsql(
        targetDataSource,
        npgsql =>
        {
            npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "product_analytics");
            npgsql.MigrationsAssembly(typeof(ProductAnalyticsDbContext).Assembly.FullName);
        }));
builder.Services.AddSingleton(workerOptions);
builder.Services.AddSingleton<ProductAnalyticsSchemaMigrator>();
builder.Services.AddSingleton<ProductAnalyticsStore>();
builder.Services.AddSingleton<ProductAnalyticsMetrics>();

if (migrateOnly)
{
    var migrationApp = builder.Build();
    var migrator = migrationApp.Services.GetRequiredService<ProductAnalyticsSchemaMigrator>();
    await migrator.ApplyAsync();
    await migrator.VerifyAsync();
    Console.WriteLine("Product analytics schema migration applied and verified.");
    return;
}

var operationalDb = config.GetConnectionString("OperationalPostgreSql") ?? config.GetConnectionString("PostgreSql");
if (string.IsNullOrWhiteSpace(operationalDb))
    throw new InvalidOperationException("ProductAnalytics.Worker requires ConnectionStrings:OperationalPostgreSql.");

var rabbit = config.GetSection("RabbitMq").Get<RabbitMqOptions>() ?? new();
if (string.IsNullOrWhiteSpace(rabbit.Host) || string.IsNullOrWhiteSpace(rabbit.Username) ||
    string.IsNullOrWhiteSpace(rabbit.Password) || rabbit.Port is <= 0 or > 65535)
    throw new InvalidOperationException("ProductAnalytics.Worker requires valid RabbitMq configuration.");

var operationalDataSource = NpgsqlDataSource.Create(operationalDb);
builder.Services.AddKeyedSingleton("operational", operationalDataSource);
builder.Services.AddDbContext<TaskTrackerDbContext>(setup => setup.UseNpgsql(operationalDataSource));
builder.Services.AddSingleton(rabbit);
builder.Services.AddHostedService<ProductAnalyticsOutboxPublisherService>();
builder.Services.AddHostedService<ProductAnalyticsConsumerService>();
builder.Services.AddHealthChecks().AddCheck<ProductAnalyticsReadiness>("product_analytics_dependencies");
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);

var host = builder.Build();
await host.Services.GetRequiredService<ProductAnalyticsSchemaMigrator>().VerifyAsync();
host.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
host.MapHealthChecks("/health/ready");
await host.RunAsync();
