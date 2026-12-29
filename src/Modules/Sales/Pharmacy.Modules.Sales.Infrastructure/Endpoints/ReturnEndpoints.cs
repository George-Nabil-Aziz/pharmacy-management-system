using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Sales.Infrastructure.Returns;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Endpoints;

/// <summary>Returns of sales, their approval and inspection (SPEC-06 §10).</summary>
public static class ReturnEndpoints
{
    private const string Read = "sales.sales.read";
    private const string Create = "sales.returns.create";
    private const string Approve = "sales.returns.approve";
    private const string Inspect = "sales.returns.inspect";

    public static IEndpointRouteBuilder MapReturnEndpoints(this IEndpointRouteBuilder app)
    {
        var sales = app.MapGroup("/api/v1/branches/{branchId}/sales");
        sales.MapGet("{saleId:guid}/returnable", async (Guid branchId, Guid saleId, HttpContext http, ReturnQuotes quotes, CancellationToken ct)
            => http.Reply(await quotes.ReturnableAsync(http.Actor(), branchId, saleId, ct))).RequirePermission(Create);

        sales.MapPost("{saleId:guid}/return-quote", async (Guid branchId, Guid saleId, ReturnQuoteInput body, HttpContext http, ReturnQuotes quotes, CancellationToken ct)
            => http.Reply(await quotes.QuoteAsync(http.Actor(), branchId, saleId, body, ct))).RequirePermission(Create);

        var returns = app.MapGroup("/api/v1/branches/{branchId}/sales-returns");
        returns.MapPost("", async (Guid branchId, CreateReturnInput body, HttpContext http, SalesReturns service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), r => Url(branchId, r.Id))).RequirePermission(Create).RequireIdempotencyKey();

        returns.MapGet("", async (Guid branchId, [AsParameters] ReturnFilter filter, int? page, int? pageSize, HttpContext http, ReturnQueries queries, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var found = await queries.SearchAsync(http.Actor(), branchId, filter, paging.Value!, ct);
            return found.IsSuccess ? found.Value!.ToResult() : http.Problem(found.Error!);
        }).RequirePermission(Read);

        returns.MapGet("inspection-queue", async (Guid branchId, int? page, int? pageSize, HttpContext http, ReturnQueries queries, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            return paging.IsSuccess ? (await queries.InspectionQueueAsync(http.Actor(), branchId, paging.Value!, ct)).ToResult() : http.Problem(paging.Error!);
        }).RequirePermission(Inspect);

        returns.MapGet("{returnId:guid}", async (Guid branchId, Guid returnId, HttpContext http, ReturnQueries queries, CancellationToken ct)
            => http.Reply(await queries.GetAsync(http.Actor(), branchId, returnId, ct))).RequirePermission(Read);

        returns.MapGet("{returnId:guid}/einvoice-snapshot", async (Guid branchId, Guid returnId, HttpContext http, InvoiceSnapshots snapshots, CancellationToken ct)
            => http.Reply(await snapshots.OfReturnAsync(http.Actor(), branchId, returnId, ct))).RequirePermission(Read);

        returns.MapPost("{returnId:guid}/approve", async (Guid branchId, Guid returnId, ApproveReturnInput body, HttpContext http, SalesReturns service, CancellationToken ct)
            => http.Reply(await service.ApproveAsync(http.Actor(), branchId, returnId, body, http.IdempotentRequest(), ct))).RequirePermission(Approve).RequireIdempotencyKey();

        returns.MapPost("{returnId:guid}/reject", async (Guid branchId, Guid returnId, RejectReturnInput body, HttpContext http, SalesReturns service, CancellationToken ct)
            => http.Reply(await service.RejectAsync(http.Actor(), branchId, returnId, body, http.IdempotentRequest(), ct))).RequirePermission(Approve).RequireIdempotencyKey();

        returns.MapPost("{returnId:guid}/lines/{lineId:guid}/disposition", async (Guid branchId, Guid returnId, Guid lineId, DispositionInput body, HttpContext http, ReturnInspection inspection, CancellationToken ct)
            => http.Reply(await inspection.SetAsync(http.Actor(), branchId, returnId, lineId, body, http.IdempotentRequest(), ct))).RequirePermission(Inspect).RequireIdempotencyKey();

        returns.MapPost("{returnId:guid}/prints", async (Guid branchId, Guid returnId, PrintInput body, HttpContext http, ReceiptPrinting printing, CancellationToken ct)
            => http.ReplyCreated(await printing.PrintReturnAsync(http.Actor(), branchId, returnId, body, http.IdempotentRequest(), ct), _ => Url(branchId, returnId)))
            .RequirePermission(Read).RequireIdempotencyKey();

        return app;
    }

    private static string Url(Guid branchId, Guid returnId) => $"/api/v1/branches/{branchId}/sales-returns/{returnId}";
}
