using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Procurement.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>Tax of the sales with one category and rate, as they were at the sale.</summary>
/// <param name="TaxCategoryCode">Null in the totals.</param>
public sealed record TaxRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TaxCategoryCode, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? RatePercent,
    decimal NetSales, decimal ReturnedNet, decimal TaxOnSales, decimal TaxReversed)
{
    /// <summary>Sales minus returns, both without tax.</summary>
    public decimal TaxableBase => NetSales - ReturnedNet;

    public decimal NetTaxCollected => TaxOnSales - TaxReversed;
}

/// <summary>Tax on sales and returns for each rate, and for information the tax on supplier invoices (US-09-17). It is not a tax return (BR-09-017, REG-06, REG-07).</summary>
public sealed class TaxSummaryReport(ReportRunner reports, ISalesAnalysis sales, IPurchaseReporting purchases) : IReport
{
    private static readonly ReportDefinition<TaxRow> Definition = new("tax-summary", true,
    [
        new("taxCategoryCode", "Tax category", "الفئة الضريبية", r => r.TaxCategoryCode),
        new("ratePercent", "Rate %", "النسبة %", r => r.RatePercent),
        new("netSales", "Sales without tax", "المبيعات بدون الضريبة", r => r.NetSales),
        new("returnedNet", "Returns without tax", "المرتجعات بدون الضريبة", r => r.ReturnedNet),
        new("taxableBase", "Taxable base", "الوعاء الضريبي", r => r.TaxableBase),
        new("taxOnSales", "Tax on sales", "ضريبة المبيعات", r => r.TaxOnSales),
        new("taxReversed", "Tax of returns", "ضريبة المرتجعات", r => r.TaxReversed),
        new("netTaxCollected", "Net tax collected", "صافي الضريبة المحصلة", r => r.NetTaxCollected),
    ]);

    public static ReportInfo About { get; } = new("tax-summary", "reports.finance.read");

    public ReportInfo Info => About;

    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct) => reports.LoadAsync(call, Definition, async (scope, token) =>
    {
        List<TaxRow> rows = [.. (await sales.GetTaxesAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, token))
            .Select(t => new TaxRow(t.TaxCategoryCode, t.RatePercent, t.NetSales, t.ReturnedNet, t.Tax, t.ReturnedTax))];
        var input = await purchases.GetInputTaxAsync(scope.OrganizationId, scope.BranchId, scope.TimeZone, scope.Period.From, scope.Period.To, token);
        var total = new TaxRow(null, null, Sum(r => r.NetSales), Sum(r => r.ReturnedNet), Sum(r => r.TaxOnSales), Sum(r => r.TaxReversed));
        return new ReportResult<TaxRow>(rows, new
        {
            total.NetSales, total.ReturnedNet, total.TaxableBase, total.TaxOnSales, total.TaxReversed, total.NetTaxCollected,
            inputTax = input, inputTaxTotal = input.Sum(i => i.Tax) + 0.00m,
        },
        [
            new("Total", "الإجمالي", total),
            // In the columns of the sales: what was bought is the base, and its tax is the last column.
            .. input.Select(i => new TotalLine<TaxRow>("Tax on supplier invoices (for information)", "ضريبة فواتير الموردين (للعلم)", new TaxRow(null, i.RatePercent, i.Net, 0.00m, i.Tax, 0.00m))),
        ])
        {
            Note = new("For information only. This report is not a tax return.", "للعلم فقط. هذا التقرير ليس إقرارًا ضريبيًا."),
        };

        decimal Sum(Func<TaxRow, decimal> value) => rows.Sum(value) + 0.00m;
    }, ct);
}
