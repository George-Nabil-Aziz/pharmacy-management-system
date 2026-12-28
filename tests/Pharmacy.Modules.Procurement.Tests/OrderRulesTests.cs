using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

public sealed class OrderRulesTests
{
    [Theory] // FR-05-034, VR-05-020
    [InlineData(10, "0", 10)]
    [InlineData(10, "9.99", 10)]
    [InlineData(10, "10", 11)]
    [InlineData(19, "5.5", 20)]
    [InlineData(100_000, "20", 120_000)]
    public void The_tolerance_is_rounded_down_to_whole_packs(int ordered, string percent, int most)
        => OrderRules.MostPacks(ordered, decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(most);

    [Fact] // FR-05-027, BR-G-18
    public void An_amount_is_rounded_for_each_line()
    {
        OrderRules.LineAmount(10, 120.0000m).Should().Be(1200.00m);
        OrderRules.LineAmount(3, 0.3350m).Should().Be(1.01m, "1.005 is rounded away from zero");
    }

    [Fact] // FR-05-033
    public void The_price_difference_has_a_sign()
    {
        OrderRules.PriceDifferencePercent(105m, 100m).Should().Be(5m);
        OrderRules.PriceDifferencePercent(2m, 3m).Should().Be(-33.33m);
    }
}
