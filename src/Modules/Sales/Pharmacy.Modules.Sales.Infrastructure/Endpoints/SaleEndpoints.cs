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

        sales.MapGet("", async (Guid branchId, [AsParameters] SaleFilter filter, int? page, int? pageSize, HttpContext http, SaleQueries queries, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var found = await queries.SearchAsync(http.Actor(), branchId, filter, paging.Value!, ct);
            return found.IsSuccess ? found.Value!.ToResult() : http.Problem(found.Error!);
        }).RequirePermission(Read);

        sales.MapGet("{saleId:guid}/einvoice-snapshot", async (Guid branchId, Guid saleId, HttpContext http, InvoiceSnapshots snapshots, CancellationToken ct)
            => http.Reply(await snapshots.OfSaleAsync(http.Actor(), branchId, saleId, ct))).RequirePermission(Read);

        // The URL of SPEC-08. The sale has the medicines that were given and the patient; Prescriptions adds the doses and logs the access.
        sales.MapGet("{saleId:guid}/dispensing-labels", async (Guid branchId, Guid saleId, string? lang, HttpContext http, DispensingLabels labels, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return http.Reply(await labels.GetAsync(http.Actor(), branchId, saleId, lang ?? ServerTexts.Language(http), http.EndpointName(), ct));
        }).RequirePermission("prescriptions.prescriptions.read");

        // Selling is enough to call it: without sales.sales.void the service asks for the approval of a manager.
        sales.MapPost("{saleId:guid}/void", async (Guid branchId, Guid saleId, VoidSaleInput body, HttpContext http, SaleVoiding voiding, CancellationToken ct)
            => http.Reply(await voiding.VoidAsync(http.Actor(), branchId, saleId, body, http.IdempotentRequest(), ct))).RequirePermission("sales.pos.sell").RequireIdempotencyKey();

        sales.MapPost("{saleId:guid}/prints", async (Guid branchId, Guid saleId, PrintInput body, HttpContext http, ReceiptPrinting printing, CancellationToken ct)
            => http.ReplyCreated(await printing.PrintAsync(http.Actor(), branchId, saleId, body, http.IdempotentRequest(), ct), _ => $"/api/v1/branches/{branchId}/sales/{saleId}"))
            .RequirePermission(Read).RequireIdempotencyKey();

        return app;
    }
}
