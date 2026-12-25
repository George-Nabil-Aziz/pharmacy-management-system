using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Stock;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Stock overview, stock card and ledger of a branch (US-04-07, US-04-08).</summary>
public static class StockEndpoints
{
    private const string Card = BatchEndpoints.BranchPath + "/medicines/{medicineId:guid}/stock-card";

    public static IEndpointRouteBuilder MapStockEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(BatchEndpoints.BranchPath + "/stock", async (Guid branchId, [AsParameters] StockFilter filter, HttpContext http, StockOverview overview, CancellationToken ct) =>
        {
            var page = await overview.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission("inventory.stock.read");

        app.MapGet(BatchEndpoints.BranchPath + "/movements", async (Guid branchId, [AsParameters] MovementFilter filter, HttpContext http, StockCard card, CancellationToken ct)
            => Reply(http, await card.ListAsync(http.Actor(), branchId, null, filter, ct))).RequirePermission("inventory.movements.read");

        app.MapGet(Card, async (Guid branchId, Guid medicineId, [AsParameters] MovementFilter filter, HttpContext http, StockCard card, CancellationToken ct)
            => Reply(http, await card.ListAsync(http.Actor(), branchId, medicineId, filter, ct))).RequirePermission("inventory.movements.read");

        app.MapPost(Card + "/export", async (Guid branchId, Guid medicineId, string? lang, [AsParameters] MovementFilter filter, HttpContext http, StockCard card, CancellationToken ct) =>
        {
            var file = await card.ExportAsync(http.Actor(), branchId, medicineId, filter, arabic: lang == "ar", ct);
            return file.IsSuccess ? Results.File(file.Value!, "text/csv; charset=utf-8", "stock-card.csv") : http.Problem(file.Error!);
        }).RequirePermission("inventory.movements.read").LimitPerUserAndHour();
        return app;
    }

    private static IResult Reply(HttpContext http, Result<CursorPage<MovementView>> page) => page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
}
