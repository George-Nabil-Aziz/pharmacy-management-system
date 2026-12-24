using System.Globalization;
using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Tests;

public class PackPriceTests
{
    [Fact] // BR-03-007 with the precision of FR-06-011 / US-06-04-AC2
    public void The_unit_price_is_explicit_or_derived_and_exists_only_for_split_packs()
    {
        new PackPrice(120m, null).UnitPrice(20, allowSplitPack: true).Should().Be(6m);
        new PackPrice(10m, null).UnitPrice(3, allowSplitPack: true).Should().Be(3.3333m);
        new PackPrice(0.0005m, null).UnitPrice(10, allowSplitPack: true).Should().Be(0.0001m, "the midpoint rounds away from zero");
        new PackPrice(120m, 7m).UnitPrice(20, allowSplitPack: true).Should().Be(7m);
        new PackPrice(120m, null).UnitPrice(20, allowSplitPack: false).Should().BeNull();
    }

    [Theory] // FR-03-020: "more than" the threshold, up or down
    [InlineData(100, 120, false)]
    [InlineData(100, 120.01, true)]
    [InlineData(100, 80, false)]
    [InlineData(100, 79.99, true)]
    public void A_large_change_is_detected(decimal before, decimal after, bool large)
        => new PackPrice(after, null).IsLargeChangeFrom(before, thresholdPercent: 20).Should().Be(large);

    [Theory] // VR-03-016, VR-03-017
    [InlineData("72", null, true, true, true)]
    [InlineData("0", null, true, false, true)]
    [InlineData("1000000", null, true, true, true)]
    [InlineData("1000000.0001", null, true, false, true)]
    [InlineData("1.00001", null, true, false, true)]
    [InlineData("72", "72", true, true, true)]
    [InlineData("72", "72.01", true, true, false)]
    [InlineData("72", "0", true, true, false)]
    [InlineData("72", "3", false, true, false)]
    public void Prices_are_checked(string pack, string? unit, bool split, bool packValid, bool unitValid)
    {
        var price = new PackPrice(decimal.Parse(pack, CultureInfo.InvariantCulture), unit is null ? null : decimal.Parse(unit, CultureInfo.InvariantCulture));

        price.IsPackPriceValid.Should().Be(packValid);
        price.IsBaseUnitPriceValid(split).Should().Be(unitValid);
    }
}
