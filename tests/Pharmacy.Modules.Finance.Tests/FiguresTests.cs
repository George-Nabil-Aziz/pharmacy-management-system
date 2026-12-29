using System.Globalization;
using FluentAssertions;
using Pharmacy.Modules.Finance.Domain;

namespace Pharmacy.Modules.Finance.Tests;

/// <summary>Derived figures of SPEC-09 §6.2, with the results of the worked example in §6.3.</summary>
public class FiguresTests
{
    [Fact] // SPEC-09 §6.3
    public void The_worked_example()
    {
        Figures.NetSales(600, 20, 100).Should().Be(480);
        Figures.AverageBasket(600, 20, 2).Should().Be(290);
        Figures.GrossMarginPct(140, 480).Should().Be(29.17m);
    }

    [Theory] // BR-09-007, BR-G-18
    [InlineData(100, 380, "26.32")]
    [InlineData(40, 100, "40.00")]
    [InlineData(-2, 10, "-20.00")]
    [InlineData(0.00125, 10, "0.01")]
    [InlineData(0.0005, 10, "0.01")] // 0.005, away from zero
    [InlineData(-0.0005, 10, "-0.01")]
    [InlineData(35, 0, null)]
    [InlineData(-1430, -1500, null)] // more returned than sold: the formula alone would show a profit of 95.33 %
    [InlineData(5, -10, null)]
    public void The_margin_has_two_decimals_and_none_without_positive_net_sales(decimal grossProfit, decimal netSales, string? percent)
        => (Figures.GrossMarginPct(grossProfit, netSales)?.ToString(CultureInfo.InvariantCulture)).Should().Be(percent);

    [Fact] // US-09-03 edge case
    public void There_is_no_average_basket_without_a_sale() => Figures.AverageBasket(0, 0, 0).Should().BeNull();

    [Fact]
    public void Retail_value_comes_from_the_price_of_the_pack() => Figures.RetailValue(10, 10, 3).Should().Be(33.33m, "a rounded unit price would give 33.30");

    [Theory] // US-09-04-AC1, US-09-06-AC1 and their edge cases
    [InlineData(380, 480, "79.17")]
    [InlineData(100, 580, "17.24")]
    [InlineData(-5, 100, "-5.00")]
    [InlineData(100, 0, null)]
    [InlineData(100, -20, null)]
    public void A_share_has_two_decimals_and_none_of_nothing(decimal part, decimal whole, string? percent)
        => (Figures.SharePct(part, whole)?.ToString(CultureInfo.InvariantCulture)).Should().Be(percent);

    [Fact] // US-09-04 edge case
    public void Packs_have_two_decimals() => Figures.Packs(10, 3).Should().Be(3.33m);
}
