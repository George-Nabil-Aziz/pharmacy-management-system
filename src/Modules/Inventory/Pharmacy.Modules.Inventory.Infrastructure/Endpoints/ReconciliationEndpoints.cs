using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Reconciling;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

/// <summary>Reconciliation runs of the organization and the value of the stock of a branch (US-04-18, US-04-26).</summary>
public static class ReconciliationEndpoints
{
    private const string Runs = "/api/v1/inventory/reconciliation-runs";
    private const string ReadRuns = "inventory.reconciliation.read";
    private static readonly Error NeedsAllBranches = new("IDENTITY.PERMISSION_DENIED", "Only users of all branches may see the reconciliation.", ErrorKind.Forbidden);

    public static IEndpointRouteBuilder MapReconciliationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Runs, async (int? page, int? pageSize, HttpContext http, Reconciliation reconciliation, CancellationToken ct) =>
        {
            var runs = http.Actor().AllBranches ? await reconciliation.ListAsync(http.Actor(), page, pageSize, ct) : Result<Page<ReconciliationRun>>.Failure(NeedsAllBranches);
            return runs.IsSuccess ? runs.Value!.ToResult() : http.Problem(runs.Error!);
        }).RequirePermission(ReadRuns);

        app.MapPost(Runs, async (HttpContext http, Reconciliation reconciliation, CancellationToken ct)
            => http.ReplyCreated(http.Actor().AllBranches ? await reconciliation.RunAsync(http.Actor().OrganizationId, http.Actor(), ct) : Result<ReconciliationRun>.Failure(NeedsAllBranches), r => $"{Runs}/{r.Id}/findings")).RequirePermission(ReadRuns);

        app.MapGet(Runs + "/{runId:guid}/findings", async (Guid runId, HttpContext http, Reconciliation reconciliation, CancellationToken ct) =>
        {
            var findings = http.Actor().AllBranches ? await reconciliation.FindingsAsync(http.Actor(), runId, ct) : Result<IReadOnlyList<ReconciliationFinding>>.Failure(NeedsAllBranches);
            return findings.IsSuccess ? Results.Ok(new { items = findings.Value }) : http.Problem(findings.Error!);
        }).RequirePermission(ReadRuns);

        app.MapGet(BatchEndpoints.BranchPath + "/valuation", async (Guid branchId, DateTimeOffset? asOf, HttpContext http, IInventoryValuation valuation, ICatalogQueries catalog, TimeProvider clock, CancellationToken ct) =>
        {
            var (now, organizationId) = (clock.GetUtcNow(), http.Actor().OrganizationId);
            if (asOf > now)
            {
                return http.Problem(Errors.Validation(("asOf", "COMMON.OUT_OF_RANGE")));
            }

            var lines = await valuation.GetAsOfAsync(organizationId, branchId, asOf ?? now, ct);
            var medicines = await catalog.GetMedicinesAsync(organizationId, null, [.. lines.Select(l => l.MedicineId)], null, ct);
            return Results.Ok(new
            {
                asOf = asOf ?? now,
                total = lines.Sum(l => l.Value),
                items = lines.Select(l => new { medicine = MedicineName.Of(medicines[l.MedicineId]), l.OnHand, l.Value }).OrderBy(l => l.medicine.TradeNameEn, StringComparer.OrdinalIgnoreCase),
            });
        }).RequirePermission(BatchQueries.CostPermission);
        return app;
    }
}
