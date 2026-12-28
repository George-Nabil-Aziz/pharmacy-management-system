using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

/// <summary>Returns to suppliers of a branch (SPEC-05 §10.1).</summary>
public static class SupplierReturnEndpoints
{
    private const string Read = "procurement.supplier-returns.read";
    private const string Create = "procurement.supplier-returns.create";

    public static IEndpointRouteBuilder MapSupplierReturnEndpoints(this IEndpointRouteBuilder app)
    {
        var returns = app.MapGroup("/api/v1/branches/{branchId}/supplier-returns");

        returns.MapGet("", async (Guid branchId, [AsParameters] SupplierReturnFilter filter, HttpContext http, SupplierReturnQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(Read);

        returns.MapGet("eligible-batches", async (Guid branchId, [AsParameters] EligibleBatchFilter filter, HttpContext http, SupplierReturnQueries queries, CancellationToken ct) =>
        {
            var batches = await queries.EligibleAsync(http.Actor(), branchId, filter, ct);
            return batches.IsSuccess ? Results.Ok(new { items = batches.Value }) : http.Problem(batches.Error!);
        }).RequirePermission(Create);

        returns.MapGet("{id:guid}", async (Guid branchId, Guid id, HttpContext http, SupplierReturnQueries queries, CancellationToken ct)
            => http.Reply(await queries.GetAsync(http.Actor(), branchId, id, ct), r => r.Etag)).RequirePermission(Read);

        returns.MapPost("", async (Guid branchId, SupplierReturnInput body, HttpContext http, SupplierReturnService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), r => $"/api/v1/branches/{branchId}/supplier-returns/{r.Id}", r => r.Etag))
            .RequirePermission(Create).RequireIdempotencyKey();

        returns.MapPut("{id:guid}", async (Guid branchId, Guid id, SupplierReturnInput body, HttpContext http, SupplierReturnService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), branchId, id, body, etag, ct), r => r.Etag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        returns.MapDelete("{id:guid}", async (Guid branchId, Guid id, HttpContext http, SupplierReturnService service, CancellationToken ct)
            => http.Reply(await service.DeleteAsync(http.Actor(), branchId, id, ct))).RequirePermission(Create);

        returns.MapPost("{id:guid}/post", async (Guid branchId, Guid id, HttpContext http, SupplierReturnService service, CancellationToken ct)
            => http.Reply(await service.PostAsync(http.Actor(), branchId, id, http.IfMatch(), http.IdempotentRequest(), ct), r => r.Etag)).RequirePermission("procurement.supplier-returns.post").RequireIdempotencyKey();

        return app;
    }
}
