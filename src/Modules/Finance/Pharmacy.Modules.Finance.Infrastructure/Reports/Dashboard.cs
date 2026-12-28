using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="Trend">Net sales of the last 14 days, today included.</param>
public sealed record SalesTile(decimal NetSales, int SaleCount, decimal? AverageBasket, IReadOnlyList<TrendDay> Trend);

public sealed record TrendDay(DateOnly BusinessDate, decimal NetSales);

public sealed record ProfitTile(decimal GrossProfit, decimal? GrossMarginPct);

public sealed record LowStockTile(int MedicineCount);

/// <param name="WithoutOwn">True when the user has an open session, whose cash is not in the figure: the count of the own drawer is blind.</param>
public sealed record OpenCashTile(int SessionCount, decimal Cash, bool WithoutOwn);

/// <summary>The figures of today. What the user may not see is missing, not null or zero.</summary>
/// <param name="BranchId">Null for all branches of the user together.</param>
public sealed record DashboardView(
    Guid? BranchId, DateOnly BusinessDate, string Currency, DateTimeOffset DataAsOf,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SalesTile? Sales,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProfitTile? Profit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LowStockTile? LowStock,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpiryValues? Expiry,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OpenCashTile? OpenCash);

/// <summary>What the pharmacy looks like now (US-09-20, FR-09-046). Each tile needs the permission of its report and has the same figures.</summary>
public sealed class Dashboard(DailySummaries summaries, IStockHistory stock, ExpiringStock expiring, ISalesAnalysis sales, ISettingsReader settings, TimeProvider clock)
{
    private const int TrendDays = 14;

    /// <param name="branchId">Null for all branches of the user; the endpoint asks for <c>reports.organization.read</c>.</param>
    public async Task<Result<DashboardView>> GetAsync(Actor actor, Guid? branchId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (seesSales, seesProfit, seesLowStock, seesExpiry) = (actor.Can("reports.sales.read"), actor.Can("reports.finance.read"), actor.Can("inventory.stock.read"), actor.Can("reports.inventory.read"));
        var seesCash = seesProfit || actor.Can("sales.cash-sessions.manage");
        if (!(seesSales || seesProfit || seesLowStock || seesExpiry || seesCash))
        {
            return Result<DashboardView>.Failure(ReportErrors.Denied);
        }

        var (o, now, calendar) = (actor.OrganizationId, clock.GetUtcNow(), new BusinessCalendar(clock));
        var branches = actor.Branches.Where(b => branchId is null || b.Id == branchId).ToList();
        var date = calendar.BusinessDateNow(branches[0].TimeZone);
        var days = new List<(DateOnly Date, DailyFigures Figures)>();
        var (low, expired, near, sessions, cash, own) = (0, 0.00m, 0.00m, 0, 0.00m, false);
        foreach (var b in branches)
        {
            var today = calendar.BusinessDateNow(b.TimeZone);
            if (seesSales || seesProfit)
            {
                days.AddRange((await summaries.ReadAsync(new FiguresBranch(o, b.Id, b.TimeZone), today.AddDays(1 - TrendDays), today, ct)).Select(d => (d.Key, d.Value)));
            }

            if (seesLowStock)
            {
                low += await stock.CountLowStockAsync(o, b.Id, ct);
            }

            if (seesExpiry)
            {
                var values = await expiring.ValuesAsync(o, b.Id, today, ct);
                (expired, near) = (expired + values.Expired, near + values.NearExpiry);
            }

            if (seesCash)
            {
                var open = await sales.GetOpenCashAsync(o, b.Id, actor.UserId, ct);
                (sessions, cash, own) = (sessions + open.SessionCount, cash + open.Cash, own || open.OwnIsOpen);
            }
        }

        var byDate = days.ToLookup(d => d.Date, d => d.Figures);
        var figures = DailyFigures.Sum(byDate[date]);
        return Result<DashboardView>.Success(new DashboardView(branchId, date, await settings.GetAsync(PharmacySettings.Currency, o, branchId, ct), now,
            seesSales ? new SalesTile(figures.NetSales, figures.SaleCount, figures.AverageBasket, [.. Enumerable.Range(1 - TrendDays, TrendDays).Select(date.AddDays).Select(d => new TrendDay(d, DailyFigures.Sum(byDate[d]).NetSales))]) : null,
            seesProfit ? new ProfitTile(figures.GrossProfit, figures.GrossMarginPct) : null,
            seesLowStock ? new LowStockTile(low) : null,
            seesExpiry ? new ExpiryValues(expired, near) : null,
            seesCash ? new OpenCashTile(sessions, cash, own) : null));
    }
}
