using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Platform.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Audit;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Audit search, user preferences and the notification center (SPEC-10 §10).</summary>
internal static class PlatformEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/audit/event-types", (HttpContext http) =>
        {
            var language = ServerTexts.Language(http);
            return Results.Ok(AuditEvents.All.Values.Select(e => new { e.Code, Name = ServerTexts.AuditEvent(language, e.Code), e.Category, e.Outcome, e.OwnerSpec, e.RetentionClass }));
        }).RequirePermission("audit.logs.read");
        api.MapGet("/audit/logs", async ([AsParameters] AuditFilter filter, HttpContext http, AuditSearch search) =>
        {
            var result = await search.SearchAsync(http.Actor(), filter, http.RequestAborted);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("audit.logs.read");
        api.MapGet("/audit/logs/{id}", async (Guid id, HttpContext http, AuditSearch search)
            => http.Reply(await search.GetAsync(http.Actor(), id, http.RequestAborted))).RequirePermission("audit.logs.read");

        api.MapGet("/audit/activity", async ([AsParameters] ActivityFilter filter, HttpContext http, ActivitySearch search) =>
        {
            var result = await search.SearchAsync(http.Actor(), filter, http.RequestAborted);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("audit.logs.read");

        // Readable while a password change is required, so that page also has the right language.
        api.MapGet("/me/preferences", async (HttpContext http, UserPreferences preferences)
            => Results.Ok(await preferences.GetAsync(http.Actor(), http.RequestAborted))).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);
        api.MapPut("/me/preferences", async (PreferencesRequest request, HttpContext http, UserPreferences preferences)
            => http.Reply(await preferences.SetAsync(http.Actor(), request, http.RequestAborted))).RequireSignedIn();

        api.MapGet("/notifications", async (string? status, string? type, Guid? branchId, string? cursor, int? limit, HttpContext http, NotificationCenter center) =>
        {
            var result = await center.ListAsync(http.Actor(), status, type, branchId, cursor, limit, http.RequestAborted);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("notifications.read");
        api.MapGet("/notifications/unread-count", async (HttpContext http, NotificationCenter center)
            => Results.Ok(await center.CountUnreadAsync(http.Actor(), http.RequestAborted))).RequirePermission("notifications.read");
        api.MapPost("/notifications/{id}/read", async (Guid id, HttpContext http, NotificationCenter center)
            => http.Reply(await center.MarkReadAsync(http.Actor(), id, http.RequestAborted))).RequirePermission("notifications.read");
        api.MapPost("/notifications/{id}/dismiss", async (Guid id, HttpContext http, NotificationCenter center)
            => http.Reply(await center.DismissAsync(http.Actor(), id, http.RequestAborted))).RequirePermission("notifications.read");
        api.MapPost("/notifications/read-all", async (Guid? branchId, string? type, HttpContext http, NotificationCenter center) =>
        {
            await center.MarkAllReadAsync(http.Actor(), branchId, type, http.RequestAborted);
            return Results.NoContent();
        }).RequirePermission("notifications.read");
    }
}
