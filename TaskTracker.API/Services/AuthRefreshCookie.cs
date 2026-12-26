using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace TaskTracker.API.Services;

public static class AuthRefreshCookie
{
    public const string CookieName = "tasktracker_refresh";
    private const string CookiePath = "/api";

    public static string? Read(HttpContext? httpContext) =>
        httpContext is not null &&
        httpContext.Request.Cookies.TryGetValue(CookieName, out var token) &&
        !string.IsNullOrWhiteSpace(token)
            ? token
            : null;

    public static void Append(HttpContext? httpContext, string refreshToken, DateTime expiresUtc, IHostEnvironment? environment)
    {
        if (httpContext is null || string.IsNullOrWhiteSpace(refreshToken))
            return;

        httpContext.Response.Cookies.Append(
            CookieName,
            refreshToken,
            BuildOptions(httpContext, environment, new DateTimeOffset(DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc))));
    }

    public static void Clear(HttpContext? httpContext, IHostEnvironment? environment)
    {
        if (httpContext is null)
            return;

        httpContext.Response.Cookies.Delete(CookieName, BuildOptions(httpContext, environment, expires: null));
    }

    private static CookieOptions BuildOptions(HttpContext httpContext, IHostEnvironment? environment, DateTimeOffset? expires) =>
        new()
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = CookiePath,
            IsEssential = true,
            Secure = httpContext.Request.IsHttps || (environment?.IsProduction() ?? false),
            Expires = expires
        };
}
