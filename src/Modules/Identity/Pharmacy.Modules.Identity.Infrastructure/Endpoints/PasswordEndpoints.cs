using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public sealed record ForgotPasswordRequest(string? Email);

public sealed record ResetPasswordRequest(string? Token, string? NewPassword);

public sealed record ConfirmEmailRequest(string? Token);

/// <summary>/api/v1/auth/password (US-01-05, US-01-06), and the confirmation of the own e-mail address.</summary>
public static class PasswordEndpoints
{
    public static IEndpointRouteBuilder MapPasswordEndpoints(this IEndpointRouteBuilder app)
    {
        var password = app.MapGroup("/api/v1/auth/password");

        password.MapPost("/change", async (ChangePasswordRequest request, HttpContext http, AuthService auth, CancellationToken ct) =>
        {
            var actor = http.Actor();
            return http.Reply(await auth.ChangePasswordAsync(actor.UserId, actor.SessionId, request.CurrentPassword ?? "", request.NewPassword ?? "", actor.CorrelationId, ct));
        }).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);

        password.MapPost("/forgot", async (ForgotPasswordRequest request, HttpContext http, PasswordResets resets, AttemptLimiter limiter, CancellationToken ct) =>
        {
            var email = EmailAddress.Normalize(request.Email ?? "");
            if (!UserFields.IsEmail(email))
            {
                return http.Problem(Errors.Validation(("email", "IDENTITY.EMAIL_INVALID")));
            }

            if (limiter.ForgotPassword(http.ClientIp(), email) is { } wait)
            {
                return http.RateLimited(wait);
            }

            var result = await resets.ForgotAsync(email, http.ClientIp(), http.TraceIdentifier, ct);
            return result.IsSuccess ? Results.Accepted(value: new { status = "accepted" }) : http.Problem(result.Error!);
        }).AllowAnonymous();

        password.MapPost("/reset", async (ResetPasswordRequest request, HttpContext http, PasswordResets resets, AttemptLimiter limiter, CancellationToken ct) =>
            limiter.RedeemToken(http.ClientIp()) is { } wait
                ? http.RateLimited(wait)
                : http.Reply(await resets.ResetAsync(request.Token ?? "", request.NewPassword ?? "", http.TraceIdentifier, ct))).AllowAnonymous();

        // The address of the user, for notifications by e-mail (US-10-15).
        app.MapPost("/api/v1/me/email-confirmation", async (HttpContext http, EmailConfirmations confirmations, AttemptLimiter limiter, CancellationToken ct) =>
        {
            if (limiter.ConfirmationLink(http.Actor().UserId) is { } wait)
            {
                return http.RateLimited(wait);
            }

            var result = await confirmations.SendAsync(http.Actor(), ct);
            return result.IsSuccess ? Results.Accepted(value: new { status = "accepted" }) : http.Problem(result.Error!);
        }).RequireSignedIn();
        app.MapPost("/api/v1/auth/email/confirm", async (ConfirmEmailRequest request, HttpContext http, EmailConfirmations confirmations, AttemptLimiter limiter, CancellationToken ct) =>
            limiter.RedeemToken(http.ClientIp()) is { } wait
                ? http.RateLimited(wait)
                : http.Reply(await confirmations.ConfirmAsync(request.Token ?? "", ct))).AllowAnonymous();

        return app;
    }
}
