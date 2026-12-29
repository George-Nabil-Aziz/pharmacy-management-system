using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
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

        api.MapPost("/audit/exports", async (AuditExportRequest request, HttpContext http, AuditExport export, FileExports files) =>
        {
            var result = await export.RequestAsync(http.Actor(), files, request, http.RequestAborted);
            return result.IsSuccess ? Results.Accepted($"/api/v1/exports/{result.Value!.Id}", result.Value) : http.Problem(result.Error!);
        }).RequirePermission("audit.logs.export");
        api.MapGet("/audit/activity", async ([AsParameters] ActivityFilter filter, HttpContext http, ActivitySearch search) =>
        {
            var result = await search.SearchAsync(http.Actor(), filter, http.RequestAborted);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("audit.logs.read");

        api.MapGet("/audit/reports/suspicious-activity", async (DateOnly? date, DateOnly? from, DateOnly? to, HttpContext http, SuspiciousActivityReport report)
            => http.Reply(await report.ReadAsync(http.Actor(), date, from, to, http.RequestAborted))).RequirePermission("audit.reports.read");

        api.MapGet("/audit/chain", async (HttpContext http, AuditVerification verification)
            => Results.Ok(await verification.StateAsync(http.Actor(), http.RequestAborted))).RequirePermission("audit.chain.verify");
        api.MapGet("/audit/chain/verifications", async (int? page, int? pageSize, HttpContext http, AuditVerification verification) =>
        {
            var result = await verification.ListAsync(http.Actor(), page, pageSize, http.RequestAborted);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("audit.chain.verify");
        api.MapGet("/audit/chain/verifications/{id:guid}", async (Guid id, HttpContext http, AuditVerification verification)
            => http.Reply(await verification.GetAsync(http.Actor(), id, http.RequestAborted))).RequirePermission("audit.chain.verify");
        api.MapPost("/audit/chain/verifications", async (VerificationRequest? request, HttpContext http, AuditVerification verification) =>
        {
            var result = await verification.RequestAsync(http.Actor(), request?.Full ?? false, http.RequestAborted);
            return result.IsSuccess ? Results.Accepted($"/api/v1/audit/chain/verifications/{result.Value!.Id}", result.Value) : http.Problem(result.Error!);
        }).RequirePermission("audit.chain.verify");

        // Readable while a password change is required, so that page also has the right language.
        api.MapGet("/me/preferences", async (HttpContext http, UserPreferences preferences)
            => Results.Ok(await preferences.GetAsync(http.Actor(), http.RequestAborted))).RequireSignedIn(allowedWhilePasswordChangeIsRequired: true);
        api.MapPut("/me/preferences", async (PreferencesRequest request, HttpContext http, UserPreferences preferences)
            => http.Reply(await preferences.SetAsync(http.Actor(), request, http.RequestAborted))).RequireSignedIn();

        api.MapGet("/me/notification-preferences", async (HttpContext http, NotificationPreferences preferences) =>
        {
            var view = await preferences.GetAsync(http.Actor(), http.RequestAborted);
            http.Response.Headers.ETag = view.Etag;
            return Results.Ok(view);
        }).RequireSignedIn();
        api.MapPut("/me/notification-preferences", async (NotificationPreferencesInput input, HttpContext http, NotificationPreferences preferences)
            => http.IfMatch() is { } etag ? http.Reply(await preferences.SetAsync(http.Actor(), input, etag, http.RequestAborted), v => v.Etag) : http.Problem(Errors.PreconditionRequired)).RequireSignedIn();

        api.MapGet("/notifications", async (string? status, string? type, Guid? branchId, string? since, string? cursor, int? limit, Guid? digest, HttpContext http, NotificationCenter center) =>
        {
            var result = await center.ListAsync(http.Actor(), status, type, branchId, since, cursor, limit, digest, http.RequestAborted);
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
