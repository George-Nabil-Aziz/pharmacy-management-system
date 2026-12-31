using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="CostValue">What was paid for the stock, as in the stock valuation.</param>
/// <param name="LastSaleDate">Null when the branch never sold it.</param>
public sealed record SlowMovingRow(MedicineRef? Medicine, CategoryRef? Category, long OnHand, decimal? OnHandPacks, decimal CostValue, DateOnly? LastSaleDate, int? DaysSinceSale);

/// <summary>Medicines with stock that nobody bought in the last days (US-09-22, FR-09-050).</summary>
public sealed class SlowMovingReport(ReportRunner reports, IStockOnHand stock, ISalesAnalysis analysis, ICatalogQueries catalog) : IReport
{
    private const int DefaultDays = 90;

    private static readonly ReportDefinition<SlowMovingRow> Definition = new("slow-moving-stock", false,
    [
        .. Group.MedicineColumns<SlowMovingRow>(r => r.Medicine),
        .. Group.CategoryColumns<SlowMovingRow>(r => r.Category),
        new("onHand", "On hand (units)", "الرصيد (وحدات)", r => r.OnHand),
        new("onHandPacks", "On hand (packs)", "الرصيد (عبوات)", r => r.OnHandPacks),
        new("costValue", "Cost value", "القيمة بالتكلفة", r => r.CostValue),
        new("lastSaleDate", "Last sale", "آخر بيع", r => r.LastSaleDate),
        new("daysSinceSale", "Days since the last sale", "أيام منذ آخر بيع", r => r.DaysSinceSale),
    ]);

    public static ReportInfo About { get; } = new("analytics/slow-moving", "reports.inventory.read");

    public ReportInfo Info => About;

    /// <summary><c>slowMovingDays</c>: 30 to 365, today included; 90 without it.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var days = call.Number("slowMovingDays", ReportErrors.InvalidAnalyticsParameter, 30, 365) ?? DefaultDays;
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var (o, b) = (scope.OrganizationId, scope.BranchId);
            var sold = (await analysis.GetByMedicineAsync(o, b, scope.Today.AddDays(1 - days), scope.Today, null, token)).Where(g => g.Quantity > 0).Select(g => g.Key).ToHashSet();
            var idle = (await stock.GetAsync(o, b, token)).Where(x => !sold.Contains(x.MedicineId)).GroupBy(x => x.MedicineId).ToList();
            Guid[] ids = [.. idle.Select(g => g.Key)];
            var medicines = await catalog.GetMedicinesAsync(o, b, ids, null, token);
            var last = await analysis.GetLastSaleDatesAsync(o, b, ids, token);
            List<SlowMovingRow> rows = [.. idle.Select(g =>
            {
                var (medicine, onHand) = (medicines[g.Key], g.Sum(x => (long)x.OnHand));
                DateOnly? date = last.TryGetValue(g.Key, out var found) ? found : null;
                return new SlowMovingRow(MedicineRef.Of(medicine), CategoryRef.Of(medicine), onHand, Figures.Packs(onHand, medicine.PackSize), g.Sum(x => x.Value) + 0.00m, date, scope.Today.DayNumber - date?.DayNumber);
            }).OrderByDescending(r => r.CostValue).ThenBy(r => r.Medicine!.Code, StringComparer.Ordinal)];
            return new ReportResult<SlowMovingRow>(rows, new SlowMovingRow(null, null, rows.Sum(r => r.OnHand), null, rows.Sum(r => r.CostValue) + 0.00m, null, null));
        }, ct);
    }
}
