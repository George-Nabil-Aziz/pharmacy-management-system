using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

/// <summary>Own sessions and sessions of other users (US-01-16).</summary>
public static class SessionEndpoints
{
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/auth/sessions", async (HttpContext http, SessionManagement sessions, CancellationToken ct) =>
            http.Reply(await sessions.ListAsync(http.Actor(), http.Actor().UserId, ct))).RequireSignedIn();

        app.MapDelete("/api/v1/auth/sessions/{sessionId:guid}", async (Guid sessionId, HttpContext http, SessionManagement sessions, CancellationToken ct) =>
        {
            var result = await sessions.RevokeAsync(http.Actor(), http.Actor().UserId, sessionId, ct);
            if (result.IsSuccess && sessionId == http.Actor().SessionId)
            {
                AuthEndpoints.ClearRefreshCookie(http); // the same as logging out
            }

            return http.Reply(result);
        }).RequireSignedIn();

        app.MapGet("/api/v1/users/{userId:guid}/sessions", async (Guid userId, HttpContext http, SessionManagement sessions, CancellationToken ct) =>
            http.Reply(await sessions.ListAsync(http.Actor(), userId, ct))).RequirePermission("identity.sessions.read");

        app.MapDelete("/api/v1/users/{userId:guid}/sessions/{sessionId:guid}", async (Guid userId, Guid sessionId, HttpContext http, SessionManagement sessions, CancellationToken ct) =>
            http.Reply(await sessions.RevokeAsync(http.Actor(), userId, sessionId, ct))).RequirePermission("identity.sessions.revoke");

        app.MapDelete("/api/v1/users/{userId:guid}/sessions", async (Guid userId, HttpContext http, SessionManagement sessions, CancellationToken ct) =>
            http.Reply(await sessions.RevokeAllAsync(http.Actor(), userId, ct))).RequirePermission("identity.sessions.revoke");

        return app;
    }
}
