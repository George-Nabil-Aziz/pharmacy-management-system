using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record LoginRequest(string? Email, string? Password);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>/api/v1/auth endpoints (SPEC-01 §10, ADR-005). The refresh token travels only in an HttpOnly cookie.</summary>
public static class AuthEndpoints
{
    public const string RefreshCookie = "pms_refresh";
    private const string CookiePath = "/api/v1/auth";

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth");

        auth.MapPost("/login", async (LoginRequest request, HttpContext http, AuthService authService, LoginRateLimiter limiter, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Email)) errors["email"] = ["COMMON.REQUIRED"];
            if (string.IsNullOrEmpty(request.Password)) errors["password"] = ["COMMON.REQUIRED"];
            if (errors.Count > 0)
            {
                return ProblemDetailsMapping.ToHttpResult(new Error("COMMON.VALIDATION_FAILED", "Validation failed.", ErrorKind.Validation, errors), http);
            }

            var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var userAgent = http.Request.Headers.UserAgent.ToString();
            var wait = limiter.TryAcquire(ip, EmailAddress.Normalize(request.Email!));
            if (wait is not null)
            {
                await authService.RecordRateLimitedAsync(request.Email!, ip, userAgent, ct);
                var seconds = Math.Max(1, (int)Math.Ceiling(wait.Value.TotalSeconds));
                http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                return ProblemDetailsMapping.ToHttpResult(new Error("COMMON.RATE_LIMITED", "Too many attempts. Please wait and try again.", ErrorKind.TooManyRequests), http);
            }

            var result = await authService.LoginAsync(request.Email!, request.Password!, ip, userAgent, ct);
            if (!result.IsSuccess)
            {
                return ProblemDetailsMapping.ToHttpResult(result.Error!, http);
            }

            var login = result.Value!;
            SetRefreshCookie(http, login.RefreshToken);
            return Results.Ok(new { accessToken = login.AccessToken, expiresIn = login.ExpiresInSeconds, sessionId = login.SessionId, restriction = login.MustChangePassword ? "PasswordChangeRequired" : null, mfaRequired = false });
        }).AllowAnonymous();

        auth.MapPost("/refresh", async (HttpContext http, AuthService authService, CancellationToken ct) =>
        {
            var token = http.Request.Cookies[RefreshCookie];
            var result = await authService.RefreshAsync(token ?? string.Empty, ct);
            if (!result.IsSuccess)
            {
                ClearRefreshCookie(http);
                return ProblemDetailsMapping.ToHttpResult(result.Error!, http);
            }

            SetRefreshCookie(http, result.Value!.RefreshToken);
            return Results.Ok(new { accessToken = result.Value.AccessToken, expiresIn = result.Value.ExpiresInSeconds });
        }).AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext http, AuthService authService, CancellationToken ct) =>
        {
            await authService.LogoutAsync(http.Actor().SessionId, ct);
            ClearRefreshCookie(http);
            return Results.NoContent();
        }).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);

        auth.MapPost("/password/change", async (ChangePasswordRequest request, HttpContext http, AuthService authService, CancellationToken ct) =>
        {
            var actor = http.Actor();
            var result = await authService.ChangePasswordAsync(actor.UserId, actor.SessionId, request.CurrentPassword ?? string.Empty, request.NewPassword ?? string.Empty, ct);
            return result.IsSuccess ? Results.NoContent() : ProblemDetailsMapping.ToHttpResult(result.Error!, http);
        }).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);

        auth.MapGet("/me", async (HttpContext http, UserStore users, CancellationToken ct) =>
        {
            var actor = http.Actor();
            var profile = (await users.GetProfileAsync(actor.UserId, ct))!;
            return Results.Ok(new
            {
                userId = profile.Id,
                organizationId = profile.OrganizationId,
                email = profile.Email,
                fullName = profile.FullName,
                status = profile.Status,
                mustChangePassword = profile.MustChangePassword,
                restriction = profile.MustChangePassword ? "PasswordChangeRequired" : null,
                roles = actor.Roles.Order(StringComparer.Ordinal),
                permissions = actor.Permissions.Order(StringComparer.Ordinal),
                allBranches = actor.AllBranches,
                branches = actor.Branches,
            });
        }).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);

        app.MapRoleEndpoints();

        return app;
    }

    private static void SetRefreshCookie(HttpContext http, string token)
        => http.Response.Cookies.Append(RefreshCookie, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            Expires = DateTimeOffset.UtcNow.Add(AuthService.RefreshSlidingLifetime),
            IsEssential = true,
        });

    private static void ClearRefreshCookie(HttpContext http)
        => http.Response.Cookies.Delete(RefreshCookie, new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = CookiePath });
}
