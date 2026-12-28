using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>What a date, medicine or category earned. The three names are null in the totals, and two of them in every row.</summary>
public sealed record ProfitRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? BusinessDate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MedicineRef? Medicine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CategoryRef? Category,
    decimal NetSales, decimal CogsSold, decimal CogsRestocked)
{
    public decimal Cogs { get; } = CogsSold - CogsRestocked;

    public decimal GrossProfit => NetSales - Cogs;

    public decimal? GrossMarginPct => Figures.GrossMarginPct(GrossProfit, NetSales);

    public bool NegativeMargin => GrossProfit < 0;

    internal static ProfitRow Sum(DateOnly? date, MedicineRef? medicine, CategoryRef? category, IReadOnlyCollection<ProfitRow> rows)
        => new(date, medicine, category, rows.Sum(r => r.NetSales) + 0.00m, rows.Sum(r => r.CogsSold) + 0.00m, rows.Sum(r => r.CogsRestocked) + 0.00m);
}

/// <summary>Net sales, cost of goods sold, gross profit and margin (US-09-05).</summary>
public sealed class ProfitReport(ReportRunner reports, ISalesReporting sales, ICatalogQueries catalog) : IReport
{
    private const string Day = "day";

    private static readonly ReportColumn<ProfitRow>[] Amounts =
    [
        new("netSales", "Net sales", "صافي المبيعات", r => r.NetSales),
        new("cogsSold", "Cost of goods sold", "تكلفة المبيعات", r => r.CogsSold),
        new("cogsRestocked", "Cost of restocked returns", "تكلفة المرتجع المعاد للمخزون", r => r.CogsRestocked),
        new("cogs", "Net cost", "صافي التكلفة", r => r.Cogs),
        new("grossProfit", "Gross profit", "مجمل الربح", r => r.GrossProfit),
        new("grossMarginPct", "Gross margin %", "هامش الربح %", r => r.GrossMarginPct),
    ];

    private static readonly Dictionary<string, ReportDefinition<ProfitRow>> Definitions = new()
    {
        [Day] = new("profit-by-day", true, [new("businessDate", "Business date", "تاريخ العمل", r => r.BusinessDate), .. Amounts]),
        [Group.Medicine] = new("profit-by-medicine", true, [.. Group.MedicineColumns<ProfitRow>(r => r.Medicine), .. Amounts]),
        [Group.Category] = new("profit-by-category", true, [.. Group.CategoryColumns<ProfitRow>(r => r.Category), .. Amounts]),
    };

    public static ReportInfo About { get; } = new("profit", "reports.finance.read");

    public ReportInfo Info => About;

    /// <summary><c>groupBy</c>: <c>day</c> (default), <c>medicine</c> or <c>category</c>. <c>negativeOnly</c>: only rows that lost money; the totals are then theirs.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var (groupBy, negativeOnly) = (call.Choice("groupBy", Definitions.Keys, ReportErrors.InvalidGroupBy), call.Flag("negativeOnly"));
        return reports.LoadAsync(call, Definitions[groupBy], async (scope, token) =>
        {
            var rows = groupBy == Day ? await ByDayAsync(scope, token) : await ByMedicineAsync(scope, groupBy == Group.Category, token);
            rows = negativeOnly ? [.. rows.Where(r => r.NegativeMargin)] : rows;
            return new ReportResult<ProfitRow>(rows, ProfitRow.Sum(null, null, null, rows));
        }, ct);
    }

    private async Task<List<ProfitRow>> ByDayAsync(ReportScope scope, CancellationToken ct)
    {
        var days = await sales.GetAmountsByDayAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, ct);
        return [.. scope.Period.Dates.Select(date => days.TryGetValue(date, out var amounts) ? Row(date, null, amounts) : new ProfitRow(date, null, null, 0.00m, 0.00m, 0.00m))];
    }

    private async Task<List<ProfitRow>> ByMedicineAsync(ReportScope scope, bool byCategory, CancellationToken ct)
    {
        var sold = await sales.GetAmountsByMedicineAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, ct);
        var medicines = await catalog.GetMedicinesAsync(scope.OrganizationId, scope.BranchId, [.. sold.Keys], null, ct);
        var rows = sold.Select(m => (Medicine: medicines[m.Key], Row: Row(null, MedicineRef.Of(medicines[m.Key]), m.Value)));
        return byCategory
            ? [.. rows.GroupBy(r => CategoryRef.Of(r.Medicine), r => r.Row).Select(g => ProfitRow.Sum(null, null, g.Key, [.. g])).OrderBy(r => r.Category!.NameEn, StringComparer.OrdinalIgnoreCase)]
            : [.. rows.Select(r => r.Row).OrderBy(r => r.Medicine!.NameEn, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Medicine!.Code, StringComparer.Ordinal)];
    }

    private static ProfitRow Row(DateOnly? date, MedicineRef? medicine, SalesAmounts a) => new(date, medicine, null, Figures.NetSales(a.GrossSales, a.Discounts, a.SalesReturns), a.CogsSold, a.CogsRestocked);
}
