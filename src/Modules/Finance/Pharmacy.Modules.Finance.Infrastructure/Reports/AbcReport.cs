using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="Share">Of the net sales of the period, in percent; null when these are not positive.</param>
/// <param name="CumulativeShare">Of this medicine and all before it.</param>
/// <param name="Class"><c>A</c>, <c>B</c> or <c>C</c>.</param>
public sealed record AbcRow(int Rank, MedicineRef? Medicine, long QuantitySold, decimal? QuantityPacks, decimal NetSales, decimal? Share, decimal? CumulativeShare, string? Class);

/// <summary>What the medicines of one class are together.</summary>
public sealed record AbcClassTotal(string Class, int MedicineCount, decimal NetSales, decimal? Share);

/// <summary>Medicines by their net sales, and which few of them bring most of it (US-09-22, FR-09-049).</summary>
public sealed class AbcReport(ReportRunner reports, ISalesAnalysis analysis, ICatalogQueries catalog) : IReport
{
    private static readonly string[] Classes = ["A", "B", "C"];

    private static readonly ReportDefinition<AbcRow> Definition = new("abc-analysis", true,
    [
        new("rank", "Rank", "الترتيب", r => r.Rank == 0 ? null : r.Rank),
        .. Group.MedicineColumns<AbcRow>(r => r.Medicine),
        new("quantitySold", "Quantity sold (units)", "الكمية المباعة (وحدات)", r => r.QuantitySold),
        new("quantityPacks", "Quantity sold (packs)", "الكمية المباعة (عبوات)", r => r.QuantityPacks),
        new("netSales", "Net sales", "صافي المبيعات", r => r.NetSales),
        new("share", "Share %", "النسبة %", r => r.Share),
        new("cumulativeShare", "Cumulative share %", "النسبة التراكمية %", r => r.CumulativeShare),
        new("class", "Class", "الفئة", r => r.Class),
    ]);

    public static ReportInfo About { get; } = new("analytics/abc", "reports.finance.read");

    public ReportInfo Info => About;

    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct) => reports.LoadAsync(call, Definition, LoadAsync, ct);

    private async Task<ReportResult<AbcRow>> LoadAsync(ReportScope scope, CancellationToken ct)
    {
        var sold = await analysis.GetByMedicineAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, null, ct);
        var medicines = await catalog.GetMedicinesAsync(scope.OrganizationId, scope.BranchId, [.. sold.Select(g => g.Key)], null, ct);
        var total = sold.Sum(NetSales) + 0.00m;
        var (rows, running) = (new List<AbcRow>(sold.Count), 0.00m);
        foreach (var g in sold.OrderByDescending(NetSales).ThenBy(g => medicines[g.Key].Code, StringComparer.Ordinal))
        {
            running += NetSales(g); // from the amounts and not from rounded shares
            var cumulative = Figures.SharePct(running, total);
            rows.Add(new AbcRow(rows.Count + 1, MedicineRef.Of(medicines[g.Key]), g.Quantity, Figures.Packs(g.Quantity, medicines[g.Key].PackSize), NetSales(g), Figures.SharePct(NetSales(g), total), cumulative, Analytics.AbcClass(cumulative)));
        }

        List<AbcClassTotal> classes = [.. Classes.Select(c =>
        {
            var of = rows.FindAll(r => r.Class == c);
            var net = of.Sum(r => r.NetSales) + 0.00m;
            return new AbcClassTotal(c, of.Count, net, Figures.SharePct(net, total));
        })];
        var all = new AbcRow(0, null, rows.Sum(r => r.QuantitySold), null, total, Figures.SharePct(total, total), null, null);
        return new ReportResult<AbcRow>(rows, new { medicineCount = rows.Count, all.QuantitySold, all.NetSales, all.Share, classes }, [new("Total", "الإجمالي", all)]);
    }

    private static decimal NetSales(SalesGroup<Guid> g) => Figures.NetSales(g.GrossSales, g.Discounts, g.SalesReturns);
}
