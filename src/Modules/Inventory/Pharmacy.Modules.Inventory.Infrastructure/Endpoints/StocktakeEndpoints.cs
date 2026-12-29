using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Stocktakes;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Stocktakes of a branch: start, count and approve (US-04-23, US-04-24, US-04-25). Whoever may only approve reads them too.</summary>
public static class StocktakeEndpoints
{
    private const string Path = BatchEndpoints.BranchPath + "/stocktakes";
    private const string One = Path + "/{id:guid}";
    private const string Manage = "inventory.stocktakes.manage";
    private const string Approve = StocktakeQueries.ApprovePermission;

    public static IEndpointRouteBuilder MapStocktakeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, async (Guid branchId, [AsParameters] StocktakeFilter filter, HttpContext http, StocktakeQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequireEitherPermission(Manage, Approve);
        app.MapPost(Path, async (Guid branchId, StocktakeInput input, HttpContext http, StocktakeService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), branchId, input, ct), d => $"{http.Request.Path}/{d.Id}", d => d.Etag)).RequirePermission(Manage);
        app.MapGet(One, async (Guid branchId, Guid id, HttpContext http, StocktakeQueries queries, CancellationToken ct)
            => http.Reply(await queries.GetAsync(http.Actor(), branchId, id, ct), d => d.Etag)).RequireEitherPermission(Manage, Approve);
        app.MapPost(One + "/start", async (Guid branchId, Guid id, HttpContext http, StocktakeService service, CancellationToken ct)
            => http.Reply(await service.StartAsync(http.Actor(), branchId, id, http.IfMatch(), ct), d => d.Etag)).RequirePermission(Manage);
        app.MapPost(One + "/cancel", async (Guid branchId, Guid id, RejectionRequest body, HttpContext http, StocktakeService service, CancellationToken ct)
            => http.Reply(await service.CancelAsync(http.Actor(), branchId, id, body.Reason, http.IfMatch(), ct), d => d.Etag)).RequirePermission(Manage);

        app.MapGet(One + "/lines", async (Guid branchId, Guid id, [AsParameters] StocktakeLineFilter filter, HttpContext http, StocktakeQueries queries, CancellationToken ct) =>
        {
            var page = await queries.LinesAsync(http.Actor(), branchId, id, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequireEitherPermission(Manage, Approve);
        app.MapPost(One + "/lines", async (Guid branchId, Guid id, FoundBatchInput input, HttpContext http, StocktakeCounting counting, CancellationToken ct)
            => http.ReplyCreated(await counting.AddAsync(http.Actor(), branchId, id, input, ct), l => $"{http.Request.Path}/{l.Id}")).RequirePermission(Manage);
        app.MapPut(One + "/lines/{lineId:guid}", async (Guid branchId, Guid id, Guid lineId, CountInput input, HttpContext http, StocktakeCounting counting, CancellationToken ct)
            => http.Reply(await counting.CountAsync(http.Actor(), branchId, id, lineId, input, ct))).RequirePermission(Manage);
        app.MapPost(One + "/submit", async (Guid branchId, Guid id, HttpContext http, StocktakeCounting counting, CancellationToken ct)
            => http.Reply(await counting.SubmitAsync(http.Actor(), branchId, id, http.IfMatch(), ct), d => d.Etag)).RequirePermission(Manage);

        app.MapPut(One + "/lines/{lineId:guid}/unit-cost", async (Guid branchId, Guid id, Guid lineId, UnitCostInput input, HttpContext http, StocktakeCounting counting, CancellationToken ct)
            => http.Reply(await counting.SetCostAsync(http.Actor(), branchId, id, lineId, input, ct))).RequirePermission(Approve);
        app.MapPost(One + "/return-for-recount", async (Guid branchId, Guid id, RecountInput input, HttpContext http, StocktakeApproval approval, CancellationToken ct)
            => http.Reply(await approval.ReturnAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), d => d.Etag)).RequirePermission(Approve);
        app.MapPost(One + "/approve", async (Guid branchId, Guid id, HttpContext http, StocktakeApproval approval, CancellationToken ct)
            => http.Reply(await approval.ApproveAsync(http.Actor(), branchId, id, http.IfMatch(), http.IdempotentRequest(), ct), d => d.Etag)).RequirePermission(Approve).RequireIdempotencyKey();
        return app;
    }
}
