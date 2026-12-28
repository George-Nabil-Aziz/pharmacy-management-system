using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record LoginRequest(string? Email, string? Password);

/// <param name="Code">Of the authenticator, or a recovery code.</param>
public sealed record LoginMfaRequest(string? MfaToken, string? Code);

/// <summary>/api/v1/auth endpoints (SPEC-01 §10, ADR-005). The refresh token travels only in an HttpOnly cookie.</summary>
public static class AuthEndpoints
{
    public const string RefreshCookie = "pms_refresh";
    private const string CookiePath = "/api/v1/auth";

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth");

        auth.MapPost("/login", async (LoginRequest request, HttpContext http, AuthService authService, AttemptLimiter limiter, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Email)) errors["email"] = ["COMMON.REQUIRED"];
            if (string.IsNullOrEmpty(request.Password)) errors["password"] = ["COMMON.REQUIRED"];
            if (errors.Count > 0)
            {
                return ProblemDetailsMapping.ToHttpResult(new Error("COMMON.VALIDATION_FAILED", "Validation failed.", ErrorKind.Validation, errors), http);
            }

            var ip = http.ClientIp();
            var userAgent = http.Request.Headers.UserAgent.ToString();
            if (limiter.Login(ip, EmailAddress.Normalize(request.Email!)) is { } wait)
            {
                await authService.RecordRateLimitedAsync(request.Email!, ip, userAgent, ct);
                return http.RateLimited(wait);
            }

            var result = await authService.LoginAsync(request.Email!, request.Password!, ip, userAgent, http.TraceIdentifier, ct);
            if (!result.IsSuccess)
            {
                return ProblemDetailsMapping.ToHttpResult(result.Error!, http);
            }

            // With a second factor there is no session, no token and no cookie before the second step.
            return result.Value!.Session is { } session
                ? SignedIn(http, session)
                : Results.Ok(new { mfaRequired = true, mfaToken = result.Value.MfaToken, expiresIn = (int)AuthService.MfaTokenLifetime.TotalSeconds });
        }).AllowAnonymous();

        auth.MapPost("/login/mfa", async (LoginMfaRequest request, HttpContext http, AuthService authService, AttemptLimiter limiter, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Code))
            {
                return http.Problem(Errors.Validation(("code", "COMMON.REQUIRED")));
            }

            if (limiter.LoginCode(http.ClientIp()) is { } wait)
            {
                return http.RateLimited(wait);
            }

            var result = await authService.CompleteMfaAsync(request.MfaToken ?? "", request.Code, http.ClientIp(), http.Request.Headers.UserAgent.ToString(), http.TraceIdentifier, ct);
            return result.IsSuccess ? SignedIn(http, result.Value!) : http.Problem(result.Error!);
        }).AllowAnonymous();

        auth.MapPost("/refresh", async (HttpContext http, AuthService authService, AttemptLimiter limiter, RequestOrigins origins, CancellationToken ct) =>
        {
            if (origins.Refusal(http.Request) is { } refusal)
            {
                return http.Problem(refusal);
            }

            if (limiter.Refresh(http.ClientIp()) is { } wait)
            {
                return http.RateLimited(wait);
            }

            var token = http.Request.Cookies[RefreshCookie];
            var result = await authService.RefreshAsync(token ?? string.Empty, http.TraceIdentifier, ct);
            if (!result.IsSuccess)
            {
                ClearRefreshCookie(http);
                return ProblemDetailsMapping.ToHttpResult(result.Error!, http);
            }

            SetRefreshCookie(http, result.Value!.RefreshToken);
            return Results.Ok(new { accessToken = result.Value.AccessToken, expiresIn = result.Value.ExpiresInSeconds });
        }).AllowAnonymous();

        // Anonymous on purpose: signing out must work with the cookie alone when the access token has expired, and repeating
        // it is not an error (US-01-04-AC2). It can only end the session whose cookie or token is presented.
        auth.MapPost("/logout", async (HttpContext http, AuthService authService, RequestOrigins origins, CancellationToken ct) =>
        {
            if (origins.Refusal(http.Request) is { } refusal)
            {
                return http.Problem(refusal);
            }

            if (http.Request.Cookies[RefreshCookie] is { Length: > 0 } cookie)
            {
                await authService.LogoutAsync(cookie, ct);
            }

            if (Guid.TryParse(http.User.FindFirst("sid")?.Value, out var sessionId))
            {
                await authService.LogoutAsync(sessionId, ct);
            }

            ClearRefreshCookie(http);
            return Results.NoContent();
        }).AllowAnonymous();

        auth.MapPost("/logout-all", async (HttpContext http, AuthService authService, CancellationToken ct) =>
        {
            var actor = http.Actor();
            var result = await authService.LogoutAllAsync(actor.OrganizationId, actor.UserId, actor.CorrelationId, ct);
            ClearRefreshCookie(http);
            return http.Reply(result);
        }).RequireSignedIn();

        auth.MapGet("/me", async (HttpContext http, UserStore users, IOrganizationDirectory organizations, CancellationToken ct) =>
        {
            var actor = http.Actor();
            var profile = (await users.GetProfileAsync(actor.UserId, ct))!;
            return Results.Ok(new
            {
                userId = profile.Id,
                organizationId = profile.OrganizationId,
                organizationName = await organizations.GetNameAsync(profile.OrganizationId, ct),
                email = profile.Email,
                fullName = profile.FullName,
                status = profile.Status,
                mustChangePassword = profile.MustChangePassword,
                mfaEnabled = actor.MfaEnabled,
                restriction = profile.MustChangePassword ? "PasswordChangeRequired" : actor.MfaEnrollmentRequired ? "MfaEnrollmentRequired" : null,
                roles = actor.Roles.Order(StringComparer.Ordinal),
                permissions = actor.Permissions.Order(StringComparer.Ordinal),
                allBranches = actor.AllBranches,
                branches = actor.Branches,
            });
        }).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true, allowedWhileMfaEnrollmentIsRequired: true);

        app.MapPasswordEndpoints();
        app.MapMfaEndpoints();
        app.MapRoleEndpoints();
        app.MapUserEndpoints();
        app.MapInvitationEndpoints();
        app.MapSessionEndpoints();
        app.MapOverrideEndpoints();

        return app;
    }

    private static IResult SignedIn(HttpContext http, LoginResult login)
    {
        SetRefreshCookie(http, login.RefreshToken);
        return Results.Ok(new { accessToken = login.AccessToken, expiresIn = login.ExpiresInSeconds, sessionId = login.SessionId, restriction = login.MustChangePassword ? "PasswordChangeRequired" : null, mfaRequired = false });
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

    internal static void ClearRefreshCookie(HttpContext http)
        => http.Response.Cookies.Delete(RefreshCookie, new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = CookiePath });
}
