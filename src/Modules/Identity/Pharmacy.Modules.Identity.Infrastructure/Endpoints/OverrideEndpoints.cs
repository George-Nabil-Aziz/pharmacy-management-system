using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

/// <summary>A manager approves an operation at a colleague's POS (US-01-17).</summary>
public static class OverrideEndpoints
{
    public static IEndpointRouteBuilder MapOverrideEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/branches/{branchId}/auth/override", async (Guid branchId, OverrideRequest request, HttpContext http, ManagerOverrides overrides, AttemptLimiter limiter, CancellationToken ct) =>
        {
            var actor = http.Actor();
            var limit = AttemptLimiter.DeniedOverrides(actor.UserId);
            if (limiter.TryAcquire(limit) is { } wait)
            {
                return http.RateLimited(wait);
            }

            var result = await overrides.GrantAsync(actor, branchId, request, http.ClientIp(), http.Request.Headers.UserAgent.ToString(), ct);
            if (result.Error?.Code != "IDENTITY.OVERRIDE_DENIED")
            {
                limiter.Release(limit); // only refused approvals count
            }

            return http.Reply(result);
        }).RequirePermission("sales.pos.sell");

        return app;
    }
}
