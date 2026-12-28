using FluentAssertions;
using Pharmacy.Modules.Finance.Domain;

namespace Pharmacy.Modules.Finance.Tests;

public sealed class DailyFiguresTests
{
    // The worked example of SPEC-09 §6.3.
    private static readonly DailyFigures Day = new(m => m switch
    {
        DailyMetric.SaleCount => 2, DailyMetric.GrossSales => 600, DailyMetric.Discounts => 20, DailyMetric.SalesReturns => 100, DailyMetric.TaxOnSales => 14, DailyMetric.CogsSold => 410, DailyMetric.CogsRestocked => 70,
        DailyMetric.WriteOffLoss => 35, DailyMetric.Expenses => 150, DailyMetric.SupplierPayments => 1000, DailyMetric.CashReceived => 480, DailyMetric.CashRefunded => 100, DailyMetric.CardReceived => 114, _ => 0,
    });

    [Fact] // SAC-09-01
    public void The_four_different_numbers_of_one_day()
    {
        (Day.NetSales, Day.GrossProfit, Day.GrossMarginPct, Day.NetCashFlow).Should().Be((480m, 140m, 29.17m, -656m));
        (Day.ContributionAfterExpenses, Day.AverageBasket, Day.CashFlowFromSales).Should().Be((-45m, 290m, 494m));
        Day.CashFlowFromSales.Should().Be(Day.NetSales + Day.NetTaxCollected, "RC-03");
    }

    [Fact] // RC-09
    public void Days_are_added_up_and_compared()
    {
        var two = DailyFigures.Sum([Day, Day, DailyFigures.Empty]);
        (two.NetSales, two.SaleCount, two.GrossMarginPct).Should().Be((960m, 4, 29.17m));
        DailyFigures.Sum([]).GrossMarginPct.Should().BeNull();
        Day.DifferencesTo(Day).Should().BeEmpty();
        Day.DifferencesTo(new DailyFigures(m => m == DailyMetric.Expenses ? 1 : Day[m])).Should().Equal(DailyMetric.Expenses);
    }

    [Fact]
    public void Changed_days_become_few_periods_of_at_most_a_month()
    {
        DateOnly D(int day) => new DateOnly(2026, 1, 1).AddDays(day);
        ReportPeriod.Covering([D(5), D(0), D(3), D(20)], 31).Should().Equal(new ReportPeriod(D(0), D(5)), new ReportPeriod(D(20), D(20)));
        ReportPeriod.Covering(Enumerable.Range(0, 70).Select(D), 31).Should().Equal(new ReportPeriod(D(0), D(30)), new ReportPeriod(D(31), D(61)), new ReportPeriod(D(62), D(69)));
        ReportPeriod.Covering([], 31).Should().BeEmpty();
    }
}
