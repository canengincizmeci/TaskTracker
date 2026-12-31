using Microsoft.AspNetCore.Localization;
using System.Text.Json.Serialization.Metadata;
using System.Globalization;
using TaskTracker.Core.Localization;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.OpenApi;
using System.Text;
using System.Text.Json.Serialization;
using TaskTracker.API.Hubs;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.DependencyResolvers.Autofac;
using TaskTracker.Bussiness.ValidationRules.FluentValidation;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.Extensions;


var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddMountedSecrets();
RequestCredentialProtection.ConfigureLogging(builder.Logging);

builder.Services.Configure<PasswordHasherOptions>(options =>
{
    options.CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3;
    options.IterationCount = 220_000;
});

var passwordRecoveryHmacSecret = builder.Configuration["PasswordRecovery:HmacSecret"];
if (string.IsNullOrWhiteSpace(passwordRecoveryHmacSecret) || passwordRecoveryHmacSecret.Length < 32)
{
    throw new InvalidOperationException(
        "Password recovery HMAC secret is missing or must contain at least 32 characters.");
}

var tokenSecurityKey = builder.Configuration["TokenOptions:SecurityKey"];
if (string.IsNullOrWhiteSpace(tokenSecurityKey) || tokenSecurityKey.Length < 32)
{
    throw new InvalidOperationException(
        "TokenOptions:SecurityKey is missing or must contain at least 32 characters.");
}

if (builder.Environment.IsProduction())
{
    if (tokenSecurityKey.Length < 64)
    {
        throw new InvalidOperationException(
            "Production TokenOptions:SecurityKey must contain at least 64 characters for HmacSha512Signature.");
    }

    var paSecret = builder.Configuration["ProductAnalytics:PseudonymizationSecret"]
        ?? builder.Configuration["ProductAnalytics:PseudonymKey"];
    if (string.IsNullOrWhiteSpace(paSecret) || paSecret.Length < 32 ||
        string.Equals(paSecret, "dev-product-analytics-hmac-secret-change-in-production", StringComparison.Ordinal) ||
        string.Equals(paSecret, "tasktracker-default-pa-pseudonym-key", StringComparison.Ordinal))
    {
        throw new InvalidOperationException(
            "Production ProductAnalytics:PseudonymizationSecret must be a dedicated secret of at least 32 characters.");
    }
}

builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());

builder.Host.ConfigureContainer<ContainerBuilder>(containerBuilder =>
{
    containerBuilder.RegisterModule(new AutofacBusinessModule());

    containerBuilder.RegisterType<SignalRNotificationManager>()
        .As<IRealtimeNotificationService>()
        .InstancePerLifetimeScope();
    containerBuilder.RegisterType<SignalRTaskCollaborationService>()
        .As<ITaskCollaborationRealtimeService>()
        .InstancePerLifetimeScope();
});



builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy
            .WithOrigins(
                "http://localhost:5173",
                "http://localhost:4173",
                "http://localhost:5188",
                "http://127.0.0.1:5188",
                "https://canncodehub.com"
            )
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders(
                "Retry-After",
                "X-Next-Before-Id",
                "X-Export-Sha256",
                "X-Correlation-Id"
            )
            .AllowCredentials();
    });
});



builder.Services.AddScoped<TaskRequestValidator>();
builder.Services.AddSingleton<MlDatasetResourceFilter>();
builder.Services.AddMlPredictionServices(builder.Configuration);
builder.Services.AddTaskFileServices(builder.Configuration, builder.Environment);
builder.Services.Configure<PersonalDataExportOptions>(
    builder.Configuration.GetSection(PersonalDataExportOptions.SectionName));
builder.Services.AddSingleton<IPersonalDataExportStore, PrivatePersonalDataExportStore>();
builder.Services.AddHostedService<PersonalDataExportBackgroundService>();
var tokenOptions = builder.Configuration.GetSection("TokenOptions");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.IncludeErrorDetails = false;
        options.SaveToken = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,

            ValidIssuer = tokenOptions["Issuer"],
            ValidAudience = tokenOptions["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(tokenOptions["SecurityKey"]!)),

            ClockSkew = TimeSpan.Zero
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = RequestCredentialProtection.ReadHubTokenAsync,
            OnTokenValidated = async context =>
            {
                var db = context.HttpContext.RequestServices.GetRequiredService<TaskTrackerDbContext>();
                var session = await SessionValidation.GetActiveSessionLanguageAsync(db, context.Principal, context.HttpContext.RequestAborted);
                if (session is null)
                    context.Fail("The session is no longer active.");
                else
                    context.HttpContext.Features.Set(session);
            }
        };
    });
builder.Services
    .AddControllers(options => options.Filters.Add<ApiMessageLocalization>())
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = ValidationResponse.InvalidModelState)
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { ApiMessageLocalization.ConfigureResultMessage }
        };
    });

builder.Services.AddDbContext<TaskTrackerDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSql")));
builder.Services.AddScoped<NotificationInbox>();

builder.Services.AddSingleton<SessionHubFilter>();
builder.Services.AddHostedService(services => services.GetRequiredService<SessionHubFilter>());
builder.Services.AddSignalR(options => options.AddFilter<SessionHubFilter>());
builder.Services.AddAuthRateLimits();
builder.Services.AddTrustedProxyHeaders(builder.Configuration);
builder.Services.AddHealthChecks().AddCheck<OperationalDatabaseHealth>("operational_database");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "JWT token gir. Örnek: Bearer eyJhbGciOi..."
    });

    c.AddSecurityRequirement(document =>
        new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecuritySchemeReference("Bearer", document),
                new List<string>()
            }
        });
});
var app = builder.Build();
app.Use(RequestCredentialProtection.RemoveQueryTokenAsync);
app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();

    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "TaskTracker API v1");
        options.RoutePrefix = string.Empty;
    });
}



app.UseMiddleware<RequestObservabilityMiddleware>();
app.UseMiddleware<ExceptionMiddleware>();
app.UseHttpsRedirection();
app.UseRouting();
app.UseCors("AllowFrontend");
app.UseRateLimiter();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    var previous = CultureInfo.CurrentUICulture;
    var language = context.Request.GetTypedHeaders().AcceptLanguage
        .Where(value => value.Quality.GetValueOrDefault(1) > 0)
        .OrderByDescending(value => value.Quality.GetValueOrDefault(1))
        .Select(value => ApplicationLanguage.Normalize(value.Value.Value))
        .FirstOrDefault(value => value is not null) ?? ApplicationLanguage.English;
    if (context.User.Identity?.IsAuthenticated == true)
        language = ApplicationLanguage.Normalize(context.Features.Get<SessionLanguage>()?.PreferredLanguage) ?? language;
    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
    context.Features.Set<IRequestCultureFeature>(
        new RequestCultureFeature(new RequestCulture(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture), null));
    try
    {
        await next(context);
    }
    finally
    {
        CultureInfo.CurrentUICulture = previous;
    }
});

app.UseAuthorization();
app.MapControllers();
app.MapHub<NotificationHub>("/hubs/notifications", options => options.CloseOnAuthenticationExpiration = true);
app.MapHub<TaskCollaborationHub>("/hubs/task-workspace", options => options.CloseOnAuthenticationExpiration = true);
app.MapHealthChecks("/health");

app.Run();

