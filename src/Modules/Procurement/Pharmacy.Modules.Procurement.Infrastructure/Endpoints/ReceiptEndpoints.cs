using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

/// <summary>Goods receipts of a branch (SPEC-05 §10.1).</summary>
public static class ReceiptEndpoints
{
    private const string Read = "procurement.receipts.read";
    private const string Create = "procurement.receipts.create";

    public static IEndpointRouteBuilder MapReceiptEndpoints(this IEndpointRouteBuilder app)
    {
        var receipts = app.MapGroup("/api/v1/branches/{branchId}/goods-receipts");

        receipts.MapGet("", async (Guid branchId, [AsParameters] ReceiptFilter filter, HttpContext http, ReceiptQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(Read);

        app.MapGet("/api/v1/branches/{branchId}/purchase-history", (Guid branchId, [AsParameters] PurchaseHistoryFilter filter, HttpContext http, PurchaseHistory history, CancellationToken ct)
            => HistoryAsync(branchId, filter, http, history, ct)).RequirePermission(Read);

        app.MapGet("/api/v1/purchase-history", ([AsParameters] PurchaseHistoryFilter filter, HttpContext http, PurchaseHistory history, CancellationToken ct)
            => HistoryAsync(null, filter, http, history, ct)).RequirePermission(Read);

        receipts.MapGet("{id:guid}", async (Guid branchId, Guid id, HttpContext http, ReceiptReader reader, CancellationToken ct)
            => http.Reply(await reader.GetAsync(http.Actor(), branchId, id, ct), r => r.Etag)).RequirePermission(Read);

        receipts.MapPost("", async (Guid branchId, ReceiptInput body, HttpContext http, ReceiptDraftService drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.CreateAsync(http.Actor(), branchId, body, ct), r => $"/api/v1/branches/{branchId}/goods-receipts/{r.Id}", r => r.Etag)).RequirePermission(Create);

        receipts.MapPut("{id:guid}", async (Guid branchId, Guid id, ReceiptInput body, HttpContext http, ReceiptDraftService drafts, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await drafts.UpdateAsync(http.Actor(), branchId, id, body, etag, ct), r => r.Etag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        receipts.MapDelete("{id:guid}", async (Guid branchId, Guid id, HttpContext http, ReceiptDraftService drafts, CancellationToken ct)
            => http.Reply(await drafts.DeleteAsync(http.Actor(), branchId, id, ct))).RequirePermission(Create);

        receipts.MapPost("{id:guid}/validate", async (Guid branchId, Guid id, HttpContext http, ReceiptDraftService drafts, CancellationToken ct)
            => http.Reply(await drafts.ValidateAsync(http.Actor(), branchId, id, ct))).RequirePermission(Create);

        receipts.MapPost("{id:guid}/post", async (Guid branchId, Guid id, HttpContext http, ReceiptPostingService posting, CancellationToken ct)
            => http.Reply(await posting.PostAsync(http.Actor(), branchId, id, http.IfMatch(), http.IdempotentRequest(), ct), r => r.Etag)).RequirePermission("procurement.receipts.post").RequireIdempotencyKey();

        receipts.MapPost("{id:guid}/reverse", async (Guid branchId, Guid id, ReasonRequest body, HttpContext http, ReceiptPostingService posting, CancellationToken ct)
            => http.Reply(await posting.ReverseAsync(http.Actor(), branchId, id, body.Reason, http.IdempotentRequest(), ct), r => r.Etag)).RequirePermission("procurement.receipts.reverse").RequireIdempotencyKey();

        return app;
    }

    private static async Task<IResult> HistoryAsync(Guid? branchId, PurchaseHistoryFilter filter, HttpContext http, PurchaseHistory history, CancellationToken ct)
    {
        var page = await history.ListAsync(http.Actor(), branchId, filter, ct);
        return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
    }
}
