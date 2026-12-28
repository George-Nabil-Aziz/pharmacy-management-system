using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="Line">Name of the figure, for example <c>grossProfit</c>. Costs, expenses and losses are positive; the results below them have been calculated.</param>
public sealed record OperatingLine(string Line, string En, string Ar, decimal Amount);

/// <summary>From net sales to what is left after expenses and losses, and the money that moved (US-09-21, FR-09-048). Management information, not net profit (BR-09-001).</summary>
public sealed class OperatingSummaryReport(ReportRunner reports, DailySummaries summaries) : IReport
{
    private static readonly (string Line, string En, string Ar, Func<DailyFigures, decimal> Amount)[] Lines =
    [
        ("netSales", "Net sales", "صافي المبيعات", f => f.NetSales),
        ("cogs", "Cost of goods sold", "تكلفة المبيعات", f => f.Cogs),
        ("grossProfit", "Gross profit", "مجمل الربح", f => f.GrossProfit),
        ("expenses", "Expenses", "المصروفات", f => f[DailyMetric.Expenses]),
        ("writeOffLoss", "Write-offs", "إعدام المخزون", f => f[DailyMetric.WriteOffLoss]),
        ("returnLoss", "Discarded returns", "مرتجعات أُعدمت", f => f[DailyMetric.ReturnLoss]),
        ("stocktakeVarianceValue", "Stocktake differences", "فروق الجرد", f => f[DailyMetric.StocktakeVarianceValue]),
        ("contributionAfterExpenses", "Left after expenses and losses", "المتبقي بعد المصروفات والخسائر", f => f.ContributionAfterExpenses),
        ("cashFlowFromSales", "Money from sales", "المحصل من المبيعات", f => f.CashFlowFromSales),
        ("supplierPayments", "Paid to suppliers", "المدفوع للموردين", f => f[DailyMetric.SupplierPayments]),
        ("netCashFlow", "Money left", "صافي حركة الأموال", f => f.NetCashFlow),
    ];

    private static readonly ReportDefinition<OperatingLine> Definition = new("operating-summary", true,
    [
        new("lineEn", "Line", "البند بالإنجليزية", r => r.En),
        new("lineAr", "Line in Arabic", "البند", r => r.Ar),
        new("amount", "Amount", "المبلغ", r => r.Amount),
    ]);

    public static ReportInfo About { get; } = new("operating-summary", "reports.finance.read") { OfOrganization = true, NeedsAllBranches = false };

    public ReportInfo Info => About;

    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var days = new List<DailyFigures>();
            foreach (var b in call.Actor.Branches.Where(b => scope.Branch is null || b.Id == scope.Branch))
            {
                days.AddRange((await summaries.ReadAsync(new FiguresBranch(scope.OrganizationId, b.Id, b.TimeZone), scope.Period.From, scope.Period.To, token)).Values);
            }

            var figures = DailyFigures.Sum(days);
            return new ReportResult<OperatingLine>([.. Lines.Select(l => new OperatingLine(l.Line, l.En, l.Ar, l.Amount(figures)))], new { figures.ContributionAfterExpenses, figures.NetCashFlow }, [])
            {
                Note = new("Management information, not net profit.", "معلومات للإدارة، وليست صافي الربح."),
            };
        }, ct);
    }
}
