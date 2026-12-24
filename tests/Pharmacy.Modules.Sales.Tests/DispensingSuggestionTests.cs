using FluentAssertions;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Tests;

public class DispensingSuggestionTests
{
    [Theory] // US-06-26-AC1, US-06-27-AC1, FR-06-058, FR-08-033
    [InlineData(30, 500, 10, true, "Pack", 3, false)]
    [InlineData(30, 20, 10, true, "Pack", 2, false)]
    [InlineData(30, 25, 10, true, "BaseUnit", 25, false)]
    [InlineData(20, 100, 14, false, "Pack", 1, false)]
    [InlineData(6, 100, 14, false, "Pack", 1, true)]
    [InlineData(42, 30, 14, false, "Pack", 2, false)]
    public void The_rest_as_far_as_it_is_in_stock(int remaining, int sellable, int packSize, bool split, string unit, int quantity, bool rounding)
        => DispensingSuggestion.Of(remaining, sellable, packSize, split).Should().Be(new DispensingSuggestion(unit, quantity, rounding));

    [Theory]
    [InlineData(0, 100, 10, true)]
    [InlineData(10, 0, 10, true)]
    [InlineData(10, 13, 14, false)]
    public void Nothing_when_nothing_can_be_dispensed(int remaining, int sellable, int packSize, bool split)
        => DispensingSuggestion.Of(remaining, sellable, packSize, split).Should().BeNull();
}
