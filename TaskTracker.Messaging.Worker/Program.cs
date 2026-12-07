using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Npgsql;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Messaging;
using TaskTracker.Messaging.Worker;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["MessagingWorker:HealthUrl"] ?? "http://127.0.0.1:9188");
var config = builder.Configuration;
if (config["TASKTRACKER_SECRETS_DIRECTORY"] is { Length: > 0 } path)
    config.AddKeyPerFile(path, optional: false);
var rabbit = config.GetSection("RabbitMq").Get<RabbitMqOptions>() ?? new();
var options = config.GetSection("MessagingWorker").Get<MessagingWorkerOptions>() ?? new();
options.ClientBaseUrl = config["ClientApp:BaseUrl"] ?? options.ClientBaseUrl;
var database = config.GetConnectionString("PostgreSql");
if (string.IsNullOrWhiteSpace(database))
    throw new InvalidOperationException("Messaging worker requires ConnectionStrings:PostgreSql.");
var developmentDatabase = builder.Environment.IsDevelopment() &&
    new NpgsqlConnectionStringBuilder(database).Host is ("localhost" or "127.0.0.1" or "::1");
// A scalar in User Secrets makes the entire list visible and replaceable as one setting.
var quarantine = config["MessagingWorker:DevelopmentInvitationQuarantine"];
if (quarantine is not null)
{
    var ids = new List<int>();
    if (quarantine != "none")
        foreach (var entry in quarantine.Split(','))
        {
            if (!int.TryParse(entry, out var id) || id <= 0 || ids.Contains(id))
                throw new InvalidOperationException("DevelopmentInvitationQuarantine requires distinct positive invitation IDs or 'none'.");
            ids.Add(id);
        }
    options.DevelopmentQuarantinedInvitationIds = ids.ToArray();
}
if ((!developmentDatabase && (quarantine is not null || options.DevelopmentDispatchAfterInvitationId.HasValue ||
        options.DevelopmentQuarantinedInvitationIds.Length > 0)) ||
    (developmentDatabase && quarantine is null && !options.DevelopmentDispatchAfterInvitationId.HasValue) ||
    options.DevelopmentDispatchAfterInvitationId is < 0 ||
    (quarantine is not null && options.DevelopmentDispatchAfterInvitationId.HasValue))
    throw new InvalidOperationException("For loopback Development PostgreSQL, configure an explicit invitation quarantine or the legacy cutoff, with one setting only.");
if (string.IsNullOrWhiteSpace(rabbit.Host) || string.IsNullOrWhiteSpace(rabbit.Username) ||
    string.IsNullOrWhiteSpace(rabbit.Password) || rabbit.Port is <= 0 or > 65535)
    throw new InvalidOperationException("Messaging worker requires a valid RabbitMq host, port and application credentials.");
if (string.IsNullOrWhiteSpace(config["Smtp:Host"]) || string.IsNullOrWhiteSpace(config["Smtp:FromEmail"]) ||
    !int.TryParse(config["Smtp:Port"], out var smtpPort) || smtpPort is <= 0 or > 65535)
    throw new InvalidOperationException("Messaging worker requires Smtp host, port and sender.");
if (options.SmtpTimeoutSeconds is < 1 or > 25 || options.MaxDeliveryAttempts is < 1 or > 10 ||
    !Uri.TryCreate(options.ClientBaseUrl, UriKind.Absolute, out var url) ||
    (url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback)) ||
    url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0 ||
    (!builder.Environment.IsDevelopment() && url.Scheme != "https"))
    throw new InvalidOperationException("Check MessagingWorker retry settings and ClientApp:BaseUrl.");

builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(35));
builder.Services.AddSingleton(rabbit);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
builder.Services.AddDbContext<TaskTrackerDbContext>((services, setup) => setup.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
builder.Services.AddSingleton<MessagingMetrics>();
builder.Services.AddSingleton<BusinessOutboxStore>();
builder.Services.AddSingleton<IOutboxPublisher, RabbitMqPublisher>();
builder.Services.AddScoped<EmailManager>();
builder.Services.AddScoped<IInvitationMailTransport, InvitationMailTransport>();
builder.Services.AddScoped<InvitationEmailDelivery>();
builder.Services.AddHostedService<BusinessOutboxPublisherService>();
builder.Services.AddHostedService<TaskInvitationEmailConsumerService>();
builder.Services.AddHealthChecks().AddCheck<MessagingReadiness>("messaging_dependencies");

var host = builder.Build();
host.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
host.MapHealthChecks("/health/ready");
await host.RunAsync();
