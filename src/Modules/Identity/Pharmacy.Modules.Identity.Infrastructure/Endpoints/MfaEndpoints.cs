using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record MfaPasswordRequest(string? CurrentPassword);

public sealed record MfaCodeRequest(string? Code);

/// <param name="Code">Of the authenticator, or a recovery code.</param>
public sealed record MfaBothRequest(string? CurrentPassword, string? Code);

/// <summary>Two-step sign-in of one's own account, and its removal by an administrator (US-01-18, US-01-19). The sign-in itself is in <see cref="AuthEndpoints"/>.</summary>
public static class MfaEndpoints
{
    public static IEndpointRouteBuilder MapMfaEndpoints(this IEndpointRouteBuilder app)
    {
        var mfa = app.MapGroup("/api/v1/auth/mfa").AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store"; // secrets that are shown once
            return await next(context);
        });

        mfa.MapGet("", async (HttpContext http, MfaEnrollment enrollment, CancellationToken ct)
            => Results.Ok(await enrollment.GetAsync(http.Actor(), ct))).RequireSignedIn(allowedWhileMfaEnrollmentIsRequired: true);

        mfa.MapPost("/totp/enroll", async (MfaPasswordRequest request, HttpContext http, MfaEnrollment enrollment, CancellationToken ct)
            => http.Reply(await enrollment.StartAsync(http.Actor(), request.CurrentPassword, ct))).RequireSignedIn(allowedWhileMfaEnrollmentIsRequired: true);

        mfa.MapPost("/totp/confirm", async (MfaCodeRequest request, HttpContext http, MfaEnrollment enrollment, AttemptLimiter limiter, CancellationToken ct)
            => limiter.EnrollmentCode(http.Actor().UserId) is { } wait ? http.RateLimited(wait) : http.Reply(await enrollment.ConfirmAsync(http.Actor(), request.Code, ct))).RequireSignedIn(allowedWhileMfaEnrollmentIsRequired: true);

        mfa.MapDelete("/totp", async ([FromBody] MfaBothRequest request, HttpContext http, MfaEnrollment enrollment, CancellationToken ct)
            => http.Reply(await enrollment.DisableAsync(http.Actor(), request.CurrentPassword, request.Code, ct))).RequireSignedIn();

        mfa.MapPost("/recovery-codes", async (MfaBothRequest request, HttpContext http, MfaEnrollment enrollment, CancellationToken ct)
            => http.Reply(await enrollment.RegenerateRecoveryCodesAsync(http.Actor(), request.CurrentPassword, request.Code, ct))).RequireSignedIn();

        app.MapDelete("/api/v1/users/{userId:guid}/mfa", async (Guid userId, HttpContext http, MfaEnrollment enrollment, CancellationToken ct)
            => http.Reply(await enrollment.ResetAsync(http.Actor(), userId, ct))).RequirePermission("identity.users.reset-password");
        return app;
    }
}
