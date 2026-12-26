using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TaskTracker.API.Controllers;
using TaskTracker.API.Services;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Utilities.Security.Cryptography;
using TaskTracker.Core.Utilities.Security.Jwt;

namespace TaskTracker.Tests;

public class AuthSessionPersistenceTests
{
    private const string Password = "Persistent session pass 42!";
    private static readonly string SigningKey = new('k', 64);

    [Fact]
    public async Task Login_sets_30_day_http_only_cookie_and_refresh_rotates_with_absolute_cap_and_logout_clears()
    {
        await using var host = await AuthPersistenceHost.StartAsync();

        var loginResponse = await host.Client.PostAsJsonAsync("/api/Auth/login", new
        {
            email = "persist@example.test",
            password = Password
        });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var setCookie = Assert.Single(loginResponse.Headers.GetValues("Set-Cookie"));
        Assert.Contains($"{AuthRefreshCookie.CookieName}=", setCookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api", setCookie, StringComparison.OrdinalIgnoreCase);

        var loginJson = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var data = loginJson.GetProperty("data");
        var accessExpiration = data.GetProperty("accessToken").GetProperty("expiration").GetDateTime();
        var refreshExpiration = data.GetProperty("refreshTokenExpiration").GetDateTime();
        var initialRefresh = data.GetProperty("refreshToken").GetString()!;

        Assert.InRange(accessExpiration - DateTime.UtcNow, TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(35));
        Assert.InRange(refreshExpiration - DateTime.UtcNow, TimeSpan.FromDays(29.9), TimeSpan.FromDays(30.1));

        // Simulate a token whose original login deadline is 10 days from now: rotation must preserve the 10-day cap.
        var cappedDeadline = DateTime.UtcNow.AddDays(10);
        await host.SetAllActiveTokenExpirationsAsync(cappedDeadline);

        var refreshResponse = await host.Client.PostAsJsonAsync("/api/Auth/refresh-token", new { });
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        var refreshJson = await refreshResponse.Content.ReadFromJsonAsync<JsonElement>();
        var rotatedData = refreshJson.GetProperty("data");
        var rotatedRefresh = rotatedData.GetProperty("refreshToken").GetString()!;
        var rotatedExpiration = rotatedData.GetProperty("refreshTokenExpiration").GetDateTime();
        Assert.NotEqual(initialRefresh, rotatedRefresh);
        Assert.True(Math.Abs((rotatedExpiration - cappedDeadline).TotalSeconds) < 2);

        // Replay/reuse of the already-rotated initial refresh token must fail AND revoke the entire session.
        var replayResponse = await host.Client.PostAsJsonAsync("/api/Auth/refresh-token", new { refreshToken = initialRefresh });
        Assert.Equal(HttpStatusCode.BadRequest, replayResponse.StatusCode);

        var afterReplayResponse = await host.Client.PostAsJsonAsync("/api/Auth/refresh-token", new { refreshToken = rotatedRefresh });
        Assert.Equal(HttpStatusCode.BadRequest, afterReplayResponse.StatusCode);

        // Fresh login, then cookie-based logout clears cookie and revokes session.
        var secondLogin = await host.Client.PostAsJsonAsync("/api/Auth/login", new
        {
            email = "persist@example.test",
            password = Password
        });
        Assert.Equal(HttpStatusCode.OK, secondLogin.StatusCode);

        var logoutResponse = await host.Client.PostAsJsonAsync("/api/Auth/logout", new { });
        Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);
        var clearedCookie = Assert.Single(logoutResponse.Headers.GetValues("Set-Cookie"));
        Assert.Contains($"{AuthRefreshCookie.CookieName}=", clearedCookie);
        Assert.Contains("expires=Thu, 01 Jan 1970", clearedCookie);

        var afterLogout = await host.Client.PostAsJsonAsync("/api/Auth/refresh-token", new { });
        Assert.Equal(HttpStatusCode.BadRequest, afterLogout.StatusCode);
    }

    private sealed class AuthPersistenceHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly SqliteConnection _connection;
        internal HttpClient Client { get; }

        private AuthPersistenceHost(WebApplication app, SqliteConnection connection, HttpClient client)
        {
            _app = app;
            _connection = connection;
            Client = client;
        }

        internal static async Task<AuthPersistenceHost> StartAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TokenOptions:SecurityKey"] = SigningKey,
                ["TokenOptions:Issuer"] = "persist-issuer",
                ["TokenOptions:Audience"] = "persist-audience",
                ["TokenOptions:AccessTokenExpiration"] = "30",
                ["TokenOptions:RefreshTokenExpirationDays"] = "30",
                ["PasswordRecovery:HmacSecret"] = new string('p', 48)
            });
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            builder.Logging.ClearProviders();

            builder.Services.AddDbContext<TaskTrackerDbContext>(options => options.UseSqlite(connection));
            builder.Services.AddScoped<IUnitOfWork>(sp => new UnitOfWork(sp.GetRequiredService<TaskTrackerDbContext>()));
            builder.Services.AddSingleton<ITokenHelper, JwtHelper>();
            builder.Services.AddSingleton<IEmailService, NoEmail>();
            builder.Services.AddSingleton<ICurrentUserService, StubCurrentUser>();
            builder.Services.AddSingleton<IPasswordHashService>(_ => PasswordHashServiceTests.Service());
            builder.Services.AddSingleton<IIdentityNormalizer, IdentityNormalizer>();
            builder.Services.AddScoped<IAuthService, AuthManager>();
            builder.Services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
            builder.Services.AddAuthRateLimits();

            var app = builder.Build();
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
                await db.Database.EnsureCreatedAsync();
                var user = new User
                {
                    Email = "persist@example.test",
                    UserName = "persist",
                    NormalizedUserName = "PERSIST",
                    FirstName = "Persist",
                    LastName = "User",
                    PasswordHash = [],
                    PasswordSalt = [],
                    Status = true,
                    IsVerified = true
                };
                var hash = PasswordHashServiceTests.Service().CreateHash(user, Password);
                user.PasswordHash = hash.Hash;
                user.PasswordSalt = hash.Salt;
                user.PasswordHashVersion = hash.Version;
                db.Users.Add(user);
                await db.SaveChangesAsync();
            }

            app.UseRouting();
            app.UseRateLimiter();
            app.MapControllers();
            await app.StartAsync();

            var handler = new HttpClientHandler { UseCookies = true, CookieContainer = new CookieContainer() };
            var client = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()) };
            return new AuthPersistenceHost(app, connection, client);
        }

        internal async Task SetAllActiveTokenExpirationsAsync(DateTime expiresUtc)
        {
            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TaskTrackerDbContext>();
            var tokens = await db.RefreshTokens.Where(t => !t.IsRevoked).ToListAsync();
            foreach (var token in tokens)
                token.Expires = expiresUtc;
            await db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
            await _connection.DisposeAsync();
        }

        private sealed class StubCurrentUser : ICurrentUserService
        {
            public int UserId => 1;
        }

        private sealed class NoEmail : IEmailService
        {
            public Task SendVerificationCodeAsync(string email, string code) => Task.CompletedTask;
            public Task SendPasswordResetCodeAsync(string email, string code) => Task.CompletedTask;
            public Task SendTaskShareInvitationEmailAsync(string email, string taskTitle, string inviterUsername, string invitationUrl) =>
                Task.CompletedTask;
        }
    }
}
