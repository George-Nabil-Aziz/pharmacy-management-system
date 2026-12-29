using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="AverageDailySales">Units a day over the last 90 days, before returns.</param>
/// <param name="UnsoldUnits">What will probably be left on the expiry date.</param>
/// <param name="ExpectedLoss">Its cost.</param>
public sealed record ExpiryForecastRow(MedicineRef? Medicine, BatchRef? Batch, int? DaysToExpiry, long OnHand, decimal? AverageDailySales, long UnsoldUnits, decimal ExpectedLoss);

/// <summary>
/// The stock that will probably expire before it is sold, when sales go on as in the last 90 days (US-09-22, FR-09-050). An estimate, and
/// always called one. Stock that has expired is in the report of the expiring stock, and nobody can sell quarantined stock.
/// </summary>
public sealed class ExpiryForecastReport(ReportRunner reports, IStockOnHand stock, ISalesAnalysis analysis, ICatalogQueries catalog) : IReport
{
    private static readonly ReportDefinition<ExpiryForecastRow> Definition = new("expiry-loss-forecast", false,
    [
        .. Group.MedicineColumns<ExpiryForecastRow>(r => r.Medicine),
        new("batchNumber", "Batch", "رقم التشغيلة", r => r.Batch?.BatchNumber),
        new("expiryDate", "Expiry date", "تاريخ الانتهاء", r => r.Batch?.ExpiryDate),
        new("daysToExpiry", "Days to expiry", "أيام حتى الانتهاء", r => r.DaysToExpiry),
        new("onHand", "On hand", "الرصيد", r => r.OnHand),
        new("averageDailySales", "Average daily sales (units)", "متوسط البيع اليومي (وحدات)", r => r.AverageDailySales),
        new("unsoldUnits", "Estimated unsold units", "وحدات متوقع عدم بيعها (تقدير)", r => r.UnsoldUnits),
        new("expectedLoss", "Estimated loss at cost", "الخسارة المتوقعة بالتكلفة (تقدير)", r => r.ExpectedLoss),
    ]);

    public static ReportInfo About { get; } = new("analytics/expiry-forecast", "reports.inventory.read");

    public ReportInfo Info => About;

    /// <summary><c>days</c>: only batches that expire within these days, 1 to 730; all of them without it.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var days = call.Number("days", ReportErrors.InvalidExpiryWindow, 1, 730);
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var (o, b, today) = (scope.OrganizationId, scope.BranchId, scope.Today);
            // Only days that are over: today would make the average too low.
            var sold = (await analysis.GetByMedicineAsync(o, b, today.AddDays(-Analytics.DemandDays), today.AddDays(-1), null, token)).ToDictionary(g => g.Key, g => g.Quantity);
            var rows = new List<ExpiryForecastRow>();
            foreach (var g in (await stock.GetAsync(o, b, token)).Where(x => x.ExpiryDate > today && x.Class != "Quarantined").GroupBy(x => x.MedicineId)) // each in the order of the expiry
            {
                var (batches, demand) = (g.ToList(), sold.GetValueOrDefault(g.Key));
                // Nobody buys what may not be sold any more.
                var unsold = Analytics.UnsoldAtExpiry([.. batches.Select(x => (x.Class == "DoNotSellWindow" ? 0 : x.ExpiryDate.DayNumber - today.DayNumber, x.OnHand))], demand);
                rows.AddRange(batches.Zip(unsold).Where(x => x.Second > 0 && (days is null || x.First.ExpiryDate <= today.AddDays(days.Value)))
                    .Select(x => new ExpiryForecastRow(new MedicineRef(g.Key, "", "", null), BatchRef.Of(x.First), x.First.ExpiryDate.DayNumber - today.DayNumber, x.First.OnHand, Figures.PerDay(demand, Analytics.DemandDays), x.Second, Figures.Cost(x.Second, x.First.UnitCost))));
            }

            var medicines = await catalog.GetMedicinesAsync(o, b, [.. rows.Select(r => r.Medicine!.Id).Distinct()], null, token);
            rows = [.. rows.Select(r => r with { Medicine = MedicineRef.Of(medicines[r.Medicine!.Id]) }).OrderByDescending(r => r.ExpectedLoss).ThenBy(r => r.Batch!.ExpiryDate).ThenBy(r => r.Medicine!.Code, StringComparer.Ordinal)];
            return new ReportResult<ExpiryForecastRow>(rows, new ExpiryForecastRow(null, null, null, rows.Sum(r => r.OnHand), null, rows.Sum(r => r.UnsoldUnits), rows.Sum(r => r.ExpectedLoss) + 0.00m))
            {
                Note = new("An estimate: it assumes that sales go on as in the last 90 days.", "تقدير: يفترض أن البيع يستمر كما كان في آخر 90 يومًا."),
            };
        }, ct);
    }
}
