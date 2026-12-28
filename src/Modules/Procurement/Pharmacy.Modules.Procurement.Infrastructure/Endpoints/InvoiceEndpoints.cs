using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.Invoices;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

/// <param name="VarianceReason">Needed when the matching found a difference beyond the tolerance.</param>
public sealed record PostInvoiceRequest(string? VarianceReason);

/// <summary>Supplier invoices of a branch (SPEC-05 §10.1).</summary>
public static class InvoiceEndpoints
{
    private const string Read = "procurement.supplier-invoices.read";
    private const string Manage = "procurement.supplier-invoices.manage";

    public static IEndpointRouteBuilder MapInvoiceEndpoints(this IEndpointRouteBuilder app)
    {
        var invoices = app.MapGroup("/api/v1/branches/{branchId}/supplier-invoices");

        invoices.MapGet("", async (Guid branchId, [AsParameters] InvoiceFilter filter, HttpContext http, InvoiceQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(Read);

        app.MapGet("/api/v1/branches/{branchId}/suppliers/{supplierId:guid}/uninvoiced-receipt-lines", async (Guid branchId, Guid supplierId, Guid? receiptId, HttpContext http, InvoiceQueries queries, CancellationToken ct)
            => http.Reply(await queries.UninvoicedAsync(http.Actor(), branchId, supplierId, receiptId, ct))).RequirePermission(Manage);

        invoices.MapGet("{id:guid}", async (Guid branchId, Guid id, HttpContext http, InvoiceReader reader, CancellationToken ct)
            => http.Reply(await reader.GetAsync(http.Actor(), branchId, id, ct), i => i.Etag)).RequirePermission(Read);

        invoices.MapPost("", async (Guid branchId, InvoiceInput body, HttpContext http, InvoiceDraftService drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.CreateAsync(http.Actor(), branchId, body, ct), i => $"/api/v1/branches/{branchId}/supplier-invoices/{i.Id}", i => i.Etag)).RequirePermission(Manage);

        invoices.MapPut("{id:guid}", async (Guid branchId, Guid id, InvoiceInput body, HttpContext http, InvoiceDraftService drafts, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await drafts.UpdateAsync(http.Actor(), branchId, id, body, etag, ct), i => i.Etag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);

        invoices.MapPost("{id:guid}/match", async (Guid branchId, Guid id, HttpContext http, InvoicePostingService posting, CancellationToken ct)
            => http.Reply(await posting.MatchAsync(http.Actor(), branchId, id, ct))).RequirePermission(Manage);

        invoices.MapPost("{id:guid}/post", async (Guid branchId, Guid id, PostInvoiceRequest? body, HttpContext http, InvoicePostingService posting, CancellationToken ct)
            => http.Reply(await posting.PostAsync(http.Actor(), branchId, id, body?.VarianceReason, http.IfMatch(), http.IdempotentRequest(), ct), i => i.Etag)).RequirePermission(Manage).RequireIdempotencyKey();

        invoices.MapPost("{id:guid}/cancel", async (Guid branchId, Guid id, ReasonRequest body, HttpContext http, InvoicePostingService posting, CancellationToken ct)
            => http.Reply(await posting.CancelAsync(http.Actor(), branchId, id, body.Reason, http.IdempotentRequest(), ct), i => i.Etag)).RequirePermission(Manage).RequireIdempotencyKey();

        return app;
    }
}
