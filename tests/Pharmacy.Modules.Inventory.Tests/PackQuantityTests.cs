using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class PackQuantityTests
{
    [Theory] // US-04-09-AC2, TS-04-061, VR-04-001
    [InlineData(5, 3, 20, 103)]
    [InlineData(null, 3, 20, 3)]
    [InlineData(5, null, 20, 100)]
    [InlineData(null, null, 20, null)]
    [InlineData(0, 0, 20, null)]
    [InlineData(-1, 30, 20, null)]
    [InlineData(1, -1, 20, null)]
    [InlineData(50_000, null, 20, 1_000_000)]
    [InlineData(50_000, 1, 20, null)]
    [InlineData(int.MaxValue, null, 10_000, null)]
    public void Packs_and_loose_units_become_base_units(int? packs, int? units, int packSize, int? expected)
        => PackQuantity.ToBaseUnits(packs, units, packSize).Should().Be(expected);
}
