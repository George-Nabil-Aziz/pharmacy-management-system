using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>Reports of a branch (SPEC-09 §10). The X- and Z-report of one cash session is an endpoint of Sales.</summary>
public static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        var reports = app.MapGroup("/api/v1/branches/{branchId}/reports");

        reports.MapGet("sales/daily", (Guid branchId, [AsParameters] ReportQuery query, HttpContext http, DailySalesReport report, CancellationToken ct)
            => report.RunAsync(http, branchId, query, ct)).RequirePermission("reports.sales.read");

        reports.MapGet("profit", (Guid branchId, [AsParameters] ReportQuery query, string? groupBy, bool? negativeOnly, HttpContext http, ProfitReport report, CancellationToken ct)
            => report.RunAsync(http, branchId, query, groupBy, negativeOnly, ct)).RequirePermission("reports.finance.read");

        reports.MapGet("cash-reconciliation", (Guid branchId, [AsParameters] ReportQuery query, Guid? cashierUserId, bool? nonZeroOnly, HttpContext http, CashReconciliationReport report, CancellationToken ct)
            => report.RunAsync(http, branchId, query, cashierUserId, nonZeroOnly, ct)).RequirePermission("reports.finance.read");

        reports.MapGet("inventory/valuation", (Guid branchId, [AsParameters] ReportQuery query, string? groupBy, [FromQuery(Name = "class")] string? stockClass, HttpContext http, ValuationReport report, CancellationToken ct)
            => report.RunAsync(http, branchId, query, groupBy, stockClass, ct)).RequirePermission("reports.inventory.read");

        reports.MapGet("inventory/near-expiry", (Guid branchId, [AsParameters] ReportQuery query, int? days, HttpContext http, NearExpiryReport report, CancellationToken ct)
            => report.RunAsync(http, branchId, query, days, ct)).RequirePermission("reports.inventory.read");

        return app;
    }
}
