using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.Endpoints;

/// <summary>Alternatives of a medicine (US-03-13).</summary>
public static class AlternativeEndpoints
{
    public static IEndpointRouteBuilder MapAlternativeEndpoints(this IEndpointRouteBuilder app)
    {
        const string path = MedicineEndpoints.Path + "/{id:guid}/alternatives";

        app.MapGet(path, async (Guid id, Guid? branchId, HttpContext http, MedicineAlternatives alternatives, CancellationToken ct)
            => http.Reply(await alternatives.ListAsync(http.Actor(), id, branchId, ct))).RequirePermission("catalog.medicines.read");

        app.MapGet(MedicineEndpoints.Path + "/{id:guid}/alternative-suggestions", async (Guid id, Guid? branchId, HttpContext http, MedicineAlternatives alternatives, CancellationToken ct)
            => http.Reply(await alternatives.SuggestAsync(http.Actor(), id, branchId, ct))).RequirePermission("catalog.medicines.read");

        app.MapPost(path, async (Guid id, AlternativeInput body, HttpContext http, MedicineAlternatives alternatives, CancellationToken ct)
            => http.ReplyCreated(await alternatives.LinkAsync(http.Actor(), id, body, ct), _ => $"{MedicineEndpoints.Path}/{id}/alternatives")).RequirePermission("catalog.medicines.update");

        app.MapDelete(path + "/{alternativeId:guid}", async (Guid id, Guid alternativeId, bool? bidirectional, HttpContext http, MedicineAlternatives alternatives, CancellationToken ct)
            => http.Reply(await alternatives.UnlinkAsync(http.Actor(), id, alternativeId, bidirectional ?? true, ct))).RequirePermission("catalog.medicines.update");
        return app;
    }
}
