using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

public sealed record BranchRef(Guid Id, string Code, string Name);

/// <summary>The figures of one branch, or of all of them together (without <paramref name="Branch"/>).</summary>
/// <param name="ClosingInventoryValue">Stock at the end of the period.</param>
/// <param name="NearExpiryValue">Now, whatever the period is.</param>
/// <param name="Share">Of the net sales of these branches, in percent; null when these are not positive.</param>
public sealed record BranchComparisonRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BranchRef? Branch,
    decimal NetSales, int SaleCount, decimal? AverageBasket, decimal GrossProfit, decimal? GrossMarginPct, decimal Expenses, decimal WriteOffLoss, decimal ContributionAfterExpenses,
    decimal ClosingInventoryValue, decimal NearExpiryValue, decimal CashVarianceTotal, decimal? Share)
{
    internal static BranchComparisonRow Of(BranchRef? branch, DailyFigures f, decimal closing, decimal nearExpiry, decimal? share) => new(branch, f.NetSales, f.SaleCount, f.AverageBasket, f.GrossProfit, f.GrossMarginPct,
        f[DailyMetric.Expenses], f[DailyMetric.WriteOffLoss], f.ContributionAfterExpenses, closing, nearExpiry, f[DailyMetric.CashVarianceTotal], share);
}

/// <summary>The branches of the user side by side (US-09-21, FR-09-047). With one branch it has one row.</summary>
public sealed class BranchComparisonReport(ReportRunner reports, DailySummaries summaries, IStockHistory stock, ExpiringStock expiring, TimeProvider clock) : IReport
{
    private static readonly ReportDefinition<BranchComparisonRow> Definition = new("branch-comparison", true,
    [
        new("branchName", "Branch", "الفرع", r => r.Branch?.Name),
        new("netSales", "Net sales", "صافي المبيعات", r => r.NetSales),
        new("share", "Share %", "النسبة %", r => r.Share),
        new("saleCount", "Sales", "عدد الفواتير", r => r.SaleCount),
        new("averageBasket", "Average basket", "متوسط الفاتورة", r => r.AverageBasket),
        new("grossProfit", "Gross profit", "مجمل الربح", r => r.GrossProfit),
        new("grossMarginPct", "Gross margin %", "هامش الربح %", r => r.GrossMarginPct),
        new("expenses", "Expenses", "المصروفات", r => r.Expenses),
        new("writeOffLoss", "Write-offs", "الإعدام", r => r.WriteOffLoss),
        new("contributionAfterExpenses", "After expenses and losses", "بعد المصروفات والخسائر", r => r.ContributionAfterExpenses),
        new("closingInventoryValue", "Stock at the end", "المخزون في نهاية الفترة", r => r.ClosingInventoryValue),
        new("nearExpiryValue", "Stock that expires soon (now)", "مخزون قارب الانتهاء (الآن)", r => r.NearExpiryValue),
        new("cashVarianceTotal", "Cash differences", "فروق الخزينة", r => r.CashVarianceTotal),
    ]);

    public static ReportInfo About { get; } = new("branch-comparison", "reports.sales.read") { OfBranch = false, OfOrganization = true, NeedsAllBranches = false, OrganizationPermissions = ["reports.finance.read"] };

    public ReportInfo Info => About;

    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var calendar = new BusinessCalendar(clock);
            var branches = new List<(BranchRef Branch, DailyFigures Figures, decimal Closing, decimal NearExpiry)>();
            foreach (var b in call.Actor.Branches)
            {
                branches.Add((new BranchRef(b.Id, b.Code, b.Name),
                    DailyFigures.Sum((await summaries.ReadAsync(new FiguresBranch(scope.OrganizationId, b.Id, b.TimeZone), scope.Period.From, scope.Period.To, token)).Values),
                    (await stock.GetAsOfAsync(scope.OrganizationId, b.Id, scope.Period.To, token)).Sum(x => x.Value) + 0.00m,
                    (await expiring.ValuesAsync(scope.OrganizationId, b.Id, calendar.BusinessDateNow(b.TimeZone), token)).NearExpiry));
            }

            var all = DailyFigures.Sum(branches.Select(b => b.Figures));
            return new ReportResult<BranchComparisonRow>([.. branches.Select(b => BranchComparisonRow.Of(b.Branch, b.Figures, b.Closing, b.NearExpiry, Domain.Figures.SharePct(b.Figures.NetSales, all.NetSales)))],
                BranchComparisonRow.Of(null, all, branches.Sum(b => b.Closing) + 0.00m, branches.Sum(b => b.NearExpiry) + 0.00m, Domain.Figures.SharePct(all.NetSales, all.NetSales)));
        }, ct);
    }
}
