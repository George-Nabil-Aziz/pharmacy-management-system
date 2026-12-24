using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Endpoints;

/// <summary>Completing and reading sales (SPEC-06 §10).</summary>
public static class SaleEndpoints
{
    private const string Read = "sales.sales.read";

    public static IEndpointRouteBuilder MapSaleEndpoints(this IEndpointRouteBuilder app)
    {
        var sales = app.MapGroup("/api/v1/branches/{branchId}/sales");

        sales.MapPost("", async (Guid branchId, CompleteSaleInput body, HttpContext http, SaleCompletion completion, CancellationToken ct)
            => http.ReplyCreated(await completion.CompleteAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), s => $"/api/v1/branches/{branchId}/sales/{s.Id}"))
            .RequirePermission("sales.pos.sell").RequireIdempotencyKey();

        sales.MapGet("{saleId:guid}", async (Guid branchId, Guid saleId, string? include, HttpContext http, SaleQueries queries, CancellationToken ct)
            => http.Reply(await queries.GetAsync(http.Actor(), branchId, saleId, include, ct))).RequirePermission(Read);

        return app;
    }
}
