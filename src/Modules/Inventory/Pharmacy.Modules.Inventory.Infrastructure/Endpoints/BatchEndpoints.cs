using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Batches of a branch (US-04-01).</summary>
public static class BatchEndpoints
{
    internal const string BranchPath = "/api/v1/branches/{branchId}/inventory";

    public static IEndpointRouteBuilder MapBatchEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(BranchPath + "/batches", async (Guid branchId, [AsParameters] BatchFilter filter, HttpContext http, BatchQueries batches, CancellationToken ct) =>
        {
            var page = await batches.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission("inventory.batches.read");

        app.MapGet(BranchPath + "/batches/{id:guid}", async (Guid branchId, Guid id, HttpContext http, BatchQueries batches, CancellationToken ct)
            => http.Reply(await batches.GetAsync(http.Actor(), branchId, id, ct), b => b.Etag)).RequirePermission("inventory.batches.read");
        return app;
    }
}
