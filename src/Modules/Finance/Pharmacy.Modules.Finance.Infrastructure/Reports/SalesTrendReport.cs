using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="From">First day of the day, week or month that is in the period; the first and the last one can be shorter. Null in the totals.</param>
/// <param name="PreviousNetSales">The same dates a year before.</param>
/// <param name="ChangePct">Null when there was nothing to compare with.</param>
public sealed record TrendRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? From, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? To, decimal NetSales, decimal PreviousNetSales)
{
    public decimal? ChangePct { get; } = Analytics.ChangePct(NetSales, PreviousNetSales);
}

/// <summary>Net sales per day, week or month beside the same time of the year before (US-09-22, FR-09-050). The figures are those of the daily summaries.</summary>
public sealed class SalesTrendReport(ReportRunner reports, DailySummaries summaries, ISettingsReader settings) : IReport
{
    private static readonly string[] Granularities = ["day", "week", "month"];

    private static readonly ReportDefinition<TrendRow> Definition = new("sales-trend", true,
    [
        new("from", "From", "من", r => r.From),
        new("to", "To", "إلى", r => r.To),
        new("netSales", "Net sales", "صافي المبيعات", r => r.NetSales),
        new("previousNetSales", "Net sales a year before", "صافي المبيعات قبل سنة", r => r.PreviousNetSales),
        new("changePct", "Change %", "التغير %", r => r.ChangePct),
    ]);

    public static ReportInfo About { get; } = new("analytics/sales-trend", "reports.finance.read");

    public ReportInfo Info => About;

    /// <summary><c>granularity</c>: <c>day</c> (default), <c>week</c> or <c>month</c>.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var granularity = call.Choice("granularity", Granularities, ReportErrors.InvalidAnalyticsParameter);
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var weekStart = Enum.Parse<DayOfWeek>(await settings.GetAsync(PharmacySettings.ReportWeekStartDay, scope.OrganizationId, null, token));
            var branch = new FiguresBranch(scope.OrganizationId, scope.BranchId, scope.TimeZone);
            var (from, to) = (scope.Period.From, scope.Period.To);
            var now = await summaries.ReadAsync(branch, from, to, token);
            // 29 February of the year before belongs to 28 February, so no day is lost and none counts twice.
            var before = (await summaries.ReadAsync(branch, from.AddYears(-1), to.AddYears(-1).AddDays(1), token)).Where(d => d.Key.AddYears(1) >= from && d.Key.AddYears(1) <= to).ToLookup(d => d.Key.AddYears(1), d => d.Value.NetSales);
            List<TrendRow> rows = [.. scope.Period.Dates.GroupBy(d => Analytics.BucketOf(d, granularity, weekStart))
                .Select(g => new TrendRow(g.Min(), g.Max(), g.Sum(d => now.TryGetValue(d, out var day) ? day.NetSales : 0) + 0.00m, g.Sum(d => before[d].Sum()) + 0.00m))];
            return new ReportResult<TrendRow>(rows, new TrendRow(null, null, rows.Sum(r => r.NetSales) + 0.00m, rows.Sum(r => r.PreviousNetSales) + 0.00m));
        }, ct);
    }
}
