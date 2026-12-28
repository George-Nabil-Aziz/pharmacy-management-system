using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Batches of a branch, their corrections and their quarantine (US-04-01, US-04-14, US-04-17).</summary>
public static class BatchEndpoints
{
    internal const string BranchPath = "/api/v1/branches/{branchId}/inventory";
    private const string Quarantine = "inventory.batches.quarantine";

    public static IEndpointRouteBuilder MapBatchEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(BranchPath + "/batches", async (Guid branchId, [AsParameters] BatchFilter filter, HttpContext http, BatchQueries batches, CancellationToken ct) =>
        {
            var page = await batches.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission("inventory.batches.read");

        app.MapGet(BranchPath + "/batches/{id:guid}", async (Guid branchId, Guid id, HttpContext http, BatchQueries batches, CancellationToken ct)
            => http.Reply(await batches.GetAsync(http.Actor(), branchId, id, ct), b => b.Etag)).RequirePermission("inventory.batches.read");

        app.MapGet(BranchPath + "/batches/{id:guid}/reclassification-target", async (Guid branchId, Guid id, string? batchNumber, string? expiry, HttpContext http, BatchQueries batches, CancellationToken ct)
            => http.Reply(await batches.ReclassificationTargetAsync(http.Actor(), branchId, id, batchNumber, expiry, ct))).RequirePermission("inventory.batches.read");

        app.MapGet(BranchPath + "/near-expiry", async (Guid branchId, Guid? medicineId, int? page, int? pageSize, HttpContext http, BatchQueries batches, CancellationToken ct) =>
        {
            var list = await batches.NearExpiryAsync(http.Actor(), branchId, medicineId, page, pageSize, ct);
            return list.IsSuccess ? list.Value!.ToResult() : http.Problem(list.Error!);
        }).RequirePermission("inventory.stock.read");

        app.MapPatch(BranchPath + "/batches/{id:guid}/metadata", async (Guid branchId, Guid id, BatchMetadataInput input, HttpContext http, BatchCorrection correction, CancellationToken ct)
            => http.Reply(await correction.CorrectAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), b => b.Etag)).RequirePermission("inventory.batches.update-metadata");

        app.MapPut(BranchPath + "/batches/{id:guid}/selling-price-override", async (Guid branchId, Guid id, BatchPriceInput input, HttpContext http, BatchCorrection correction, CancellationToken ct)
            => http.Reply(await correction.SetPriceAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), b => b.Etag)).RequirePermission("inventory.batches.update-metadata");

        app.MapPost(BranchPath + "/batches/{id:guid}/quarantine", async (Guid branchId, Guid id, QuarantineInput input, HttpContext http, BatchQuarantine quarantine, CancellationToken ct)
            => http.Reply(await quarantine.QuarantineAsync(http.Actor(), branchId, id, input, ct), b => b.Etag)).RequirePermission(Quarantine);

        app.MapPost(BranchPath + "/batches/{id:guid}/release", async (Guid branchId, Guid id, ReleaseInput input, HttpContext http, BatchQuarantine quarantine, CancellationToken ct)
            => http.Reply(await quarantine.ReleaseAsync(http.Actor(), branchId, id, input, ct), b => b.Etag)).RequirePermission(Quarantine);

        app.MapPost("/api/v1/inventory/recalls", async (RecallInput input, HttpContext http, BatchQuarantine quarantine, CancellationToken ct)
            => http.Reply(await quarantine.RecallAsync(http.Actor(), input, http.IdempotentRequest(), ct))).RequirePermission(Quarantine).RequireIdempotencyKey();
        return app;
    }
}
