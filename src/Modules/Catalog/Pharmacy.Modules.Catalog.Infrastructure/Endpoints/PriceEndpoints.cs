using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.Endpoints;

public sealed record ReasonRequest(string? Reason);

/// <summary>Organization price, branch override, history and the effective price of a branch (US-03-07, US-03-08, US-03-19), and shelf labels with that price (US-03-18).</summary>
public static class PriceEndpoints
{
    private const string Update = "catalog.prices.update";
    private const string BranchPath = "/api/v1/branches/{branchId}/catalog/medicines";
    private const string LabelPath = "/api/v1/branches/{branchId}/catalog/shelf-labels";

    public static IEndpointRouteBuilder MapPriceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPut(MedicineEndpoints.Path + "/{id:guid}/price", async (Guid id, PriceChangeInput input, HttpContext http, PriceService service, CancellationToken ct)
            => http.Reply(await service.SetOrganizationPriceAsync(http.Actor(), id, input, http.IfMatch(), ct), m => m.Etag)).RequirePermission(Update);

        app.MapGet(MedicineEndpoints.Path + "/{id:guid}/price-history", async (Guid id, string? scope, int? page, int? pageSize, HttpContext http, PriceService service, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var history = await service.HistoryAsync(http.Actor(), id, scope, paging.Value!, ct);
            return history.IsSuccess ? history.Value!.ToResult() : http.Problem(history.Error!);
        }).RequirePermission("catalog.medicines.read");

        app.MapPut(BranchPath + "/{id:guid}/price", async (Guid branchId, Guid id, PriceChangeInput input, HttpContext http, PriceService service, CancellationToken ct)
            => http.Reply(await service.SetBranchPriceAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), m => m.Etag)).RequirePermission(Update);

        app.MapDelete(BranchPath + "/{id:guid}/price", async (Guid branchId, Guid id, [FromBody] ReasonRequest body, HttpContext http, PriceService service, CancellationToken ct)
            => http.Reply(await service.RemoveBranchPriceAsync(http.Actor(), branchId, id, body.Reason, ct))).RequirePermission(Update);

        app.MapGet(BranchPath + "/{id:guid}/effective", (Guid branchId, Guid id, HttpContext http, ICatalogQueries catalog, CancellationToken ct)
            => EffectiveAsync(http, catalog, branchId, id, CatalogErrors.MedicineNotFound, ct)).RequirePermission("catalog.medicines.read");

        app.MapGet(BranchPath + "/by-barcode/{code}/effective", async (Guid branchId, string code, HttpContext http, ICatalogQueries catalog, CancellationToken ct)
            => await EffectiveAsync(http, catalog, branchId, await catalog.FindByBarcodeAsync(http.Actor().OrganizationId, code, ct) ?? Guid.Empty, CatalogErrors.BarcodeNotFound, ct))
            .RequirePermission("catalog.medicines.read");

        // Changes nothing; a POST because the list of medicines is too long for an address.
        app.MapPost(LabelPath, async (Guid branchId, ShelfLabelRequest request, HttpContext http, ShelfLabels labels, CancellationToken ct)
            => http.Reply(await labels.PrepareAsync(http.Actor(), branchId, request, ct))).RequirePermission("catalog.medicines.read");
        return app;
    }

    private static async Task<IResult> EffectiveAsync(HttpContext http, ICatalogQueries catalog, Guid branchId, Guid id, Error notFound, CancellationToken ct)
    {
        var actor = http.Actor();
        return (await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, [id], null, ct)).TryGetValue(id, out var medicine)
            ? Results.Ok(actor.Can("catalog.costs.read") ? medicine : medicine with { LastPurchaseCost = null })
            : http.Problem(notFound);
    }
}
