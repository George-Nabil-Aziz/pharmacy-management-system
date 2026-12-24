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

        return app;
    }
}
