using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Reordering;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Reorder settings and the low-stock list of a branch (US-04-16).</summary>
public static class ReorderEndpoints
{
    private const string Settings = BatchEndpoints.BranchPath + "/reorder-settings";
    private const string Read = "inventory.stock.read";
    private const string Manage = "inventory.reorder-settings.manage";

    public static IEndpointRouteBuilder MapReorderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Settings, async (Guid branchId, Guid? medicineId, int? page, int? pageSize, HttpContext http, ReorderSettings settings, CancellationToken ct) =>
        {
            var list = await settings.ListAsync(http.Actor(), branchId, medicineId, page, pageSize, ct);
            return list.IsSuccess ? list.Value!.ToResult() : http.Problem(list.Error!);
        }).RequirePermission(Read);

        app.MapPut(Settings + "/{medicineId:guid}", async (Guid branchId, Guid medicineId, ReorderSettingInput input, HttpContext http, ReorderSettings settings, CancellationToken ct)
            => http.Reply(await settings.SaveAsync(http.Actor(), branchId, medicineId, input, http.IfMatch(), ct), x => x.Etag)).RequirePermission(Manage);

        app.MapPost(Settings + "/import", async (Guid branchId, HttpContext http, ReorderSettings settings, CancellationToken ct) =>
        {
            var imported = await settings.ImportAsync(http.Actor(), branchId, http.Request, ct);
            return imported.IsSuccess ? Results.Ok(new { imported = imported.Value }) : http.Problem(imported.Error!);
        }).RequirePermission(Manage).LimitPerUserAndHour();

        app.MapGet(BatchEndpoints.BranchPath + "/low-stock", async (Guid branchId, HttpContext http, ReorderSettings settings, CancellationToken ct)
            => Results.Ok(new { items = await settings.LowStockAsync(http.Actor(), branchId, ct) })).RequirePermission(Read);
        return app;
    }
}
