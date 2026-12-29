using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.Orders;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

public sealed record SubmitOrderRequest(bool? AcknowledgeCreditLimit);

/// <summary>Purchase orders of a branch (SPEC-05 §10.1).</summary>
public static class PurchaseOrderEndpoints
{
    private const string Read = "procurement.purchase-orders.read";
    private const string Create = "procurement.purchase-orders.create";
    private const string Approve = "procurement.purchase-orders.approve";

    public static IEndpointRouteBuilder MapPurchaseOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var orders = app.MapGroup("/api/v1/branches/{branchId}/purchase-orders");

        orders.MapGet("", async (Guid branchId, [AsParameters] PurchaseOrderFilter filter, HttpContext http, PurchaseOrderQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(Read);

        orders.MapGet("{id:guid}", async (Guid branchId, Guid id, HttpContext http, PurchaseOrderReader reader, CancellationToken ct)
            => http.Reply(await reader.GetAsync(http.Actor(), branchId, id, ct), o => o.Etag)).RequirePermission(Read);

        orders.MapGet("{id:guid}/receivable-lines", async (Guid branchId, Guid id, HttpContext http, PurchaseOrderReader reader, CancellationToken ct)
            => http.Reply(await reader.GetReceivableAsync(http.Actor(), branchId, id, ct))).RequirePermission("procurement.receipts.create");

        orders.MapPost("", async (Guid branchId, PurchaseOrderInput body, HttpContext http, PurchaseOrderDraftService drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.CreateAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), o => $"/api/v1/branches/{branchId}/purchase-orders/{o.Id}", o => o.Etag))
            .RequirePermission(Create).RequireIdempotencyKey();

        orders.MapPut("{id:guid}", async (Guid branchId, Guid id, PurchaseOrderInput body, HttpContext http, PurchaseOrderDraftService drafts, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await drafts.UpdateAsync(http.Actor(), branchId, id, body, etag, ct), o => o.Etag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        orders.MapPost("{id:guid}/submit", async (Guid branchId, Guid id, SubmitOrderRequest? body, HttpContext http, PurchaseOrderWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.SubmitAsync(http.Actor(), branchId, id, body?.AcknowledgeCreditLimit == true, http.IfMatch(), ct), o => o.Etag)).RequirePermission(Create);

        orders.MapPost("{id:guid}/approve", async (Guid branchId, Guid id, HttpContext http, PurchaseOrderWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.ApproveAsync(http.Actor(), branchId, id, http.IfMatch(), ct), o => o.Etag)).RequirePermission(Approve);

        orders.MapPost("{id:guid}/reject", async (Guid branchId, Guid id, ReasonRequest body, HttpContext http, PurchaseOrderWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.RejectAsync(http.Actor(), branchId, id, body.Reason, http.IfMatch(), ct), o => o.Etag)).RequirePermission(Approve);

        orders.MapPost("{id:guid}/cancel", async (Guid branchId, Guid id, ReasonRequest body, HttpContext http, PurchaseOrderWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.CancelAsync(http.Actor(), branchId, id, body.Reason, http.IfMatch(), ct), o => o.Etag)).RequirePermission("procurement.purchase-orders.cancel");

        orders.MapPost("{id:guid}/close", async (Guid branchId, Guid id, ReasonRequest? body, HttpContext http, PurchaseOrderWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.CloseAsync(http.Actor(), branchId, id, body?.Reason, http.IfMatch(), ct), o => o.Etag)).RequirePermission(Approve);

        const string suggestions = "/api/v1/branches/{branchId}/purchase-suggestions";
        app.MapGet(suggestions, async (Guid branchId, HttpContext http, PurchaseSuggestions service, CancellationToken ct)
            => http.Reply(await service.ListAsync(http.Actor(), branchId, ct))).RequirePermission(Read);

        app.MapPost(suggestions + "/create-orders", async (Guid branchId, SuggestedOrdersInput body, HttpContext http, PurchaseOrderDraftService drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.CreateSuggestedAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), _ => $"/api/v1/branches/{branchId}/purchase-orders"))
            .RequirePermission(Create).RequireIdempotencyKey();

        return app;
    }
}
