using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>A path for every report (SPEC-09 §10). The X- and Z-report of one cash session is an endpoint of Sales.</summary>
public static class ReportEndpoints
{
    private const string Projections = "reports.projections.manage";

    private static readonly ReportInfo[] All = [DailySalesReport.About, ProfitReport.About, CashReconciliationReport.About, ValuationReport.About, NearExpiryReport.About, SupplierAgingReport.About, ExpensesReport.About,
        SalesAnalysisReport.About, ReturnsReport.About, TaxSummaryReport.About, RollForwardReport.About, LossReport.About, PurchaseReport.About, BranchComparisonReport.About, OperatingSummaryReport.About,
        AbcReport.About, SalesTrendReport.About, SlowMovingReport.About, ExpiryForecastReport.About];

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        foreach (var report in All)
        {
            if (report.OfBranch)
            {
                app.MapGet($"/api/v1/branches/{{branchId}}/reports/{report.Path}", (Guid branchId, HttpContext http, Db db, CancellationToken ct) => AnswerAsync(http, db, report, branchId, ct)).RequirePermission(report.Permission);
            }

            if (report.OfOrganization)
            {
                app.MapGet($"/api/v1/reports/{report.Path}", (HttpContext http, Db db, CancellationToken ct) => AnswerAsync(http, db, report, null, ct)).RequirePermission(ReportAccess.Organization);
            }
        }

        // The same report for those who pay the suppliers (SPEC-05 §10.1); the other path is for those who read the reports (SPEC-09 §10).
        const string ledger = "procurement.supplier-ledger.read";
        app.MapGet("/api/v1/branches/{branchId}/supplier-aging", (Guid branchId, HttpContext http, Db db, CancellationToken ct) => AnswerAsync(http, db, SupplierAgingReport.About, branchId, ct, ledger)).RequirePermission(ledger);
        app.MapGet("/api/v1/supplier-aging", (HttpContext http, Db db, CancellationToken ct) => AnswerAsync(http, db, SupplierAgingReport.About, null, ct, ledger)).RequirePermission(ReportAccess.Organization);

        app.MapPost("/api/v1/report-exports", async (ReportExportRequest request, HttpContext http, ReportExports exports, CancellationToken ct) =>
        {
            var export = await exports.RequestAsync(http.Actor(), request, ct);
            return export.IsSuccess ? Results.Accepted($"/api/v1/exports/{export.Value!.Id}", export.Value) : http.Problem(export.Error!);
        }).RequirePermission(ReportAccess.Export);

        // Which tiles there are depends on the permissions of the user, so the service checks them; the branch is checked as everywhere.
        app.MapGet("/api/v1/branches/{branchId}/dashboard", async (Guid branchId, HttpContext http, Dashboard dashboard, CancellationToken ct) => http.Reply(await dashboard.GetAsync(http.Actor(), branchId, ct))).RequireSignedIn();
        app.MapGet("/api/v1/dashboard", async (HttpContext http, Dashboard dashboard, CancellationToken ct) => http.Reply(await dashboard.GetAsync(http.Actor(), null, ct))).RequirePermission(ReportAccess.Organization);

        var summaries = app.MapGroup("/api/v1/branches/{branchId}/reports/projections");
        summaries.MapGet("", async (Guid branchId, HttpContext http, DailySummaries service, CancellationToken ct) => Results.Ok(await service.StateAsync(http.Actor(), branchId, ct))).RequirePermission(Projections);
        summaries.MapPost("rebuild", async (Guid branchId, RebuildRequest request, HttpContext http, DailySummaries service, CancellationToken ct) =>
        {
            var rebuild = await service.RequestRebuildAsync(http.Actor(), branchId, request, http.IdempotentRequest(), ct);
            return rebuild.IsSuccess ? Results.Accepted($"/api/v1/branches/{branchId}/reports/projections", rebuild.Value) : http.Problem(rebuild.Error!);
        }).RequirePermission(Projections).RequireIdempotencyKey();
        return app;
    }

    /// <param name="permission">Instead of the permission of the report.</param>
    private static async Task<IResult> AnswerAsync(HttpContext http, Db db, ReportInfo info, Guid? branchId, CancellationToken ct, string? permission = null)
    {
        var actor = http.Actor();
        var query = http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString());
        var csv = query.GetValueOrDefault("format") == "csv";
        if ((info.Check(actor, branchId, permission) ?? (csv && !actor.Can(ReportAccess.Export) ? ReportErrors.Denied : null)) is { } denied)
        {
            return http.Problem(denied);
        }

        var report = http.RequestServices.GetServices<IReport>().Single(r => r.Info == info);
        var loaded = await report.LoadAsync(new ReportCall(actor, branchId, query, ReportMode.Interactive), ct);
        if (!loaded.IsSuccess)
        {
            return http.Problem(loaded.Error!);
        }

        var result = loaded.Value!;
        if (!csv)
        {
            return Results.Ok(result.Page());
        }

        // FR-09-042: the file is sent only when the entry is written.
        var tooLarge = result.RowCount > ReportRunner.MaxCsvRows;
        await db.TransactAsync(async s =>
        {
            await s.AuditAsync(actor, "FINANCE.REPORT_EXPORTED", "Report", Guid.CreateVersion7(),
                after: new { report = result.Name, parameters = query, format = "csv", result.RowCount, outcome = tooLarge ? "TooManyRows" : "Completed" }, branchId: branchId);
            return Result.Success();
        }, ct);
        if (tooLarge)
        {
            return http.Problem(ReportErrors.TooLarge);
        }

        using var file = new MemoryStream(); // at most 5,000 lines
        await result.WriteCsv(file, query.GetValueOrDefault("lang") == "ar");
        return Results.File(file.ToArray(), CsvType, FileName(result));
    }

    internal const string CsvType = "text/csv; charset=utf-8";

    internal static string FileName(LoadedReport report) => $"{report.Name}-{Iso(report.Period.From)}-{Iso(report.Period.To)}.csv";

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
