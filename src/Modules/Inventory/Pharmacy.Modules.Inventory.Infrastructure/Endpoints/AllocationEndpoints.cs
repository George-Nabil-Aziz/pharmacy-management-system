using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

public sealed record FefoPreviewRequest(IReadOnlyList<AllocationLine?>? Lines);

/// <summary>Shows which batches a sale would take now (FR-04-021). Costs are never part of it.</summary>
public static class AllocationEndpoints
{
    public static IEndpointRouteBuilder MapAllocationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(BatchEndpoints.BranchPath + "/fefo-preview", async (Guid branchId, FefoPreviewRequest body, HttpContext http, StockContexts contexts, IInventoryAllocation allocation, ICatalogQueries catalog, CancellationToken ct) =>
        {
            var actor = http.Actor();
            IReadOnlyList<AllocationLine> lines = [.. (body.Lines ?? []).OfType<AllocationLine>()]; // drops JSON nulls
            var context = await contexts.CreateAsync(actor, branchId, ct);
            var preview = await allocation.PreviewAsync(context, lines, actor.Can("inventory.batches.override-fefo"), ct);
            if (preview.Failure is { } failure && preview.Shortages.Count == 0)
            {
                return http.Problem(new Error(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind.ToString()), failure.FieldErrors, failure.Extensions));
            }

            var medicineIds = lines.Select(l => l.MedicineId).Distinct().ToArray();
            if ((await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, medicineIds, null, ct)).Count < medicineIds.Length)
            {
                return http.Problem(InventoryErrors.NotFound);
            }

            // Shortages are part of the answer and not an error: the POS shows how much there is.
            return Results.Ok(new
            {
                context.BusinessDate,
                lines = preview.Lines.Select(l => new { l.LineKey, l.MedicineId, batches = l.Batches.Select(b => new { b.BatchId, b.BatchNumber, b.ExpiryDate, b.Quantity, b.SellingPriceOverride, b.IsFefoOverride }) }),
                preview.Shortages,
            });
        }).RequirePermission("inventory.stock.read");
        return app;
    }
}
