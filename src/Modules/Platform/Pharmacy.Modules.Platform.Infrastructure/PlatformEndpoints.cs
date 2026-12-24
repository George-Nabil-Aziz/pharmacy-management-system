using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Platform.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Audit;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Audit search, user preferences and the notification center (SPEC-10 §10).</summary>
internal static class PlatformEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/audit/event-types", () => Results.Ok(AuditEvents.All.Values)).RequirePermission("audit.logs.read");
        api.MapGet("/audit/logs", async ([AsParameters] AuditFilter filter, HttpContext http, AuditSearch search) =>
        {
            var result = await search.SearchAsync(http.Actor(), filter, http.RequestAborted);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("audit.logs.read");
        api.MapGet("/audit/logs/{id}", async (Guid id, HttpContext http, AuditSearch search)
            => http.Reply(await search.GetAsync(http.Actor(), id, http.RequestAborted))).RequirePermission("audit.logs.read");

        // Readable while a password change is required, so that page also has the right language.
        api.MapGet("/me/preferences", async (HttpContext http, UserPreferences preferences)
            => Results.Ok(await preferences.GetAsync(http.Actor(), http.RequestAborted))).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);
        api.MapPut("/me/preferences", async (PreferencesRequest request, HttpContext http, UserPreferences preferences)
            => http.Reply(await preferences.SetAsync(http.Actor(), request, http.RequestAborted))).RequireSignedIn();
    }
}
