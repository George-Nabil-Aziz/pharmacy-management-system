using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Platform.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Types of notifications and the rules about their recipients (US-10-11, SPEC-10 §10).</summary>
internal static class NotificationRuleEndpoints
{
    private const string Manage = "notifications.rules.manage";
    private const string Organization = "/notification-rules";
    private const string Branch = "/branches/{branchId}/notification-rules";

    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        api.MapGet("/notification-types", (HttpContext http) =>
        {
            var language = ServerTexts.Language(http);
            return Results.Ok(NotificationRoutes.All.Values.Select(r => new { r.Type, Name = ServerTexts.NotificationTitle(language, r.Key), r.Severity, Mandatory = r.IsMandatory, Personal = r.IsPersonal }));
        }).RequirePermission(NotificationRules.ReadPermission);

        api.MapGet(Organization, async (HttpContext http, NotificationRules rules)
            => http.Reply(await rules.ListAsync(http.Actor(), null, http.RequestAborted))).RequirePermission(Manage);
        api.MapPut(Organization + "/{type}", async (string type, NotificationRuleInput input, HttpContext http, NotificationRules rules)
            => http.Reply(await rules.SaveAsync(http.Actor(), null, type, input, http.IfMatch(), http.RequestAborted), r => r.Etag!)).RequirePermission(Manage);

        api.MapGet(Branch, async (Guid branchId, HttpContext http, NotificationRules rules)
            => http.Reply(await rules.ListAsync(http.Actor(), branchId, http.RequestAborted))).RequirePermission(Manage);
        api.MapPut(Branch + "/{type}", async (Guid branchId, string type, NotificationRuleInput input, HttpContext http, NotificationRules rules)
            => http.Reply(await rules.SaveAsync(http.Actor(), branchId, type, input, http.IfMatch(), http.RequestAborted), r => r.Etag!)).RequirePermission(Manage);
        api.MapDelete(Branch + "/{type}", async (Guid branchId, string type, HttpContext http, NotificationRules rules)
            => http.Reply(await rules.RemoveAsync(http.Actor(), branchId, type, http.RequestAborted))).RequirePermission(Manage);
    }
}
