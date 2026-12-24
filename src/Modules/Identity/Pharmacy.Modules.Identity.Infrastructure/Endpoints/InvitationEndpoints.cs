using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record InvitationTokenRequest(string? Token);

public sealed record AcceptInvitationRequest(string? Token, string? Password);

/// <summary>Inviting users, and the anonymous endpoints behind the link in the e-mail (US-01-11).</summary>
public static class InvitationEndpoints
{
    public static IEndpointRouteBuilder MapInvitationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/users/invitations", async (NewUser request, HttpContext http, Invitations invitations, CancellationToken ct) =>
        {
            var result = await invitations.InviteAsync(http.Actor(), request, ct);
            return result.IsSuccess
                ? Results.Created($"/api/v1/users/{result.Value!.Id}", new { userId = result.Value.Id, status = result.Value.Status })
                : http.Problem(result.Error!);
        }).RequirePermission("identity.users.create");

        app.MapPost("/api/v1/users/{userId:guid}/invitation/resend", async (Guid userId, HttpContext http, Invitations invitations, CancellationToken ct) =>
            http.Reply(await invitations.ResendAsync(http.Actor(), userId, ct))).RequirePermission("identity.users.create");

        app.MapDelete("/api/v1/users/{userId:guid}/invitation", async (Guid userId, HttpContext http, Invitations invitations, CancellationToken ct) =>
            http.Reply(await invitations.RevokeAsync(http.Actor(), userId, ct))).RequirePermission("identity.users.create");

        app.MapPost("/api/v1/auth/invitations/validate", async (InvitationTokenRequest request, HttpContext http, Invitations invitations, AttemptLimiter limiter, CancellationToken ct) =>
            limiter.RedeemToken(http.ClientIp()) is { } wait
                ? http.RateLimited(wait)
                : http.Reply(await invitations.ValidateAsync(request.Token ?? "", ct))).AllowAnonymous();

        app.MapPost("/api/v1/auth/invitations/accept", async (AcceptInvitationRequest request, HttpContext http, Invitations invitations, AttemptLimiter limiter, CancellationToken ct) =>
            limiter.RedeemToken(http.ClientIp()) is { } wait
                ? http.RateLimited(wait)
                : http.Reply(await invitations.AcceptAsync(request.Token ?? "", request.Password ?? "", http.TraceIdentifier, ct))).AllowAnonymous();

        return app;
    }
}
