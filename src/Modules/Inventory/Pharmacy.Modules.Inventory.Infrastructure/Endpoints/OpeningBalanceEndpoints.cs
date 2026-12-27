using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Documents;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Opening balances of a branch (US-04-09, US-04-10).</summary>
public static class OpeningBalanceEndpoints
{
    private const string Path = BatchEndpoints.BranchPath + "/opening-balances";
    private const string Manage = "inventory.opening-balances.manage";

    public static IEndpointRouteBuilder MapOpeningBalanceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapDocumentReads(Path, DocumentType.OpeningBalance, Manage);
        app.MapDiscard(Path, DocumentType.OpeningBalance, Manage);

        app.MapPost(Path, async (Guid branchId, OpeningBalanceInput input, HttpContext http, OpeningBalanceService service, CancellationToken ct)
            => http.ReplyCreated(await service.SaveAsync(http.Actor(), branchId, null, input, null, ct), d => Location(branchId, d), d => d.Etag)).RequirePermission(Manage);

        app.MapPut(Path + "/{id:guid}", async (Guid branchId, Guid id, OpeningBalanceInput input, HttpContext http, OpeningBalanceService service, CancellationToken ct)
            => http.Reply(await service.SaveAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), d => d.Etag)).RequirePermission(Manage);

        app.MapPost(Path + "/import", async (Guid branchId, HttpContext http, OpeningBalanceImport import, CancellationToken ct)
            => http.ReplyCreated(await import.ImportAsync(http.Actor(), branchId, http.Request, ct), i => Location(branchId, i.Document), i => i.Document.Etag)).RequirePermission(Manage).LimitPerUserAndHour();

        app.MapPost(Path + "/{id:guid}/post", async (Guid branchId, Guid id, HttpContext http, OpeningBalanceService service, CancellationToken ct)
            => http.Reply(await service.PostAsync(http.Actor(), branchId, id, http.IfMatch(), http.IdempotentRequest(), ct), d => d.Etag)).RequirePermission(Manage).RequireIdempotencyKey();

        app.MapGet(Path + "/lock", async (Guid branchId, HttpContext http, OpeningBalanceService service, CancellationToken ct)
            => Results.Ok(await service.GetLockAsync(http.Actor(), branchId, ct))).RequirePermission(Manage);

        app.MapPost(Path + "/lock", async (Guid branchId, HttpContext http, OpeningBalanceService service, CancellationToken ct)
            => http.Reply(await service.LockAsync(http.Actor(), branchId, ct))).RequirePermission(Manage);
        return app;
    }

    /// <summary>List and detail, the same for every type of stock document.</summary>
    internal static void MapDocumentReads(this IEndpointRouteBuilder app, string path, string type, string permission)
    {
        app.MapGet(path, async (Guid branchId, [AsParameters] DocumentFilter filter, HttpContext http, StockDocuments documents, CancellationToken ct) =>
        {
            var page = await documents.ListAsync(http.Actor(), branchId, type, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(permission);

        app.MapGet(path + "/{id:guid}", async (Guid branchId, Guid id, HttpContext http, StockDocuments documents, CancellationToken ct)
            => http.Reply(await documents.GetAsync(http.Actor(), branchId, type, id, ct), d => d.Etag)).RequirePermission(permission);
    }

    /// <summary>Removes a draft (BR-04-033), for whoever may create such a document.</summary>
    internal static void MapDiscard(this IEndpointRouteBuilder app, string path, string type, string permission)
        => app.MapDelete(path + "/{id:guid}", async (Guid branchId, Guid id, HttpContext http, StockDocuments documents, CancellationToken ct)
            => http.Reply(await documents.DiscardAsync(http.Actor(), branchId, type, id, http.IfMatch(), ct))).RequirePermission(permission);

    private static string Location(Guid branchId, StockDocumentView document) => $"/api/v1/branches/{branchId}/inventory/opening-balances/{document.Id}";
}
