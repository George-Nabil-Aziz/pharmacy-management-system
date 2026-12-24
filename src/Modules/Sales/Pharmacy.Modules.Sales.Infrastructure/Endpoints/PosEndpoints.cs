using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Endpoints;

/// <summary>What the POS reads before a sale (SPEC-06 §10).</summary>
public static class PosEndpoints
{
    private const string Sell = "sales.pos.sell";

    public static IEndpointRouteBuilder MapPosEndpoints(this IEndpointRouteBuilder app)
    {
        var pos = app.MapGroup("/api/v1/branches/{branchId}/pos");

        pos.MapGet("medicines/search", async (Guid branchId, string? q, int? limit, HttpContext http, PosMedicines medicines, CancellationToken ct) =>
        {
            var found = await medicines.SearchAsync(http.Actor(), branchId, q, limit, ct);
            return found.IsSuccess ? Results.Ok(new { items = found.Value }) : http.Problem(found.Error!);
        }).RequirePermission(Sell);

        pos.MapGet("medicines/by-barcode/{code}", async (Guid branchId, string code, HttpContext http, PosMedicines medicines, CancellationToken ct)
            => http.Reply(await medicines.FindByBarcodeAsync(http.Actor(), branchId, code, ct))).RequirePermission(Sell);

        pos.MapPost("quote", async (Guid branchId, QuoteInput body, HttpContext http, QuoteService quotes, CancellationToken ct)
            => http.Reply(await quotes.QuoteAsync(http.Actor(), branchId, body, ct))).RequirePermission(Sell);

        return app;
    }
}
