using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class ReorderTests
{
    [Theory] // US-04-16-AC2, BR-04-025
    [InlineData(120, 18, 30, 102, 4)]
    [InlineData(120, 60, 30, 60, 2)]
    [InlineData(120, 120, 30, 0, 0)]
    [InlineData(120, 500, 30, 0, 0)]
    public void The_suggestion_fills_up_to_the_maximum_in_whole_packs(int max, long sellable, int packSize, int units, int packs)
        => Reorder.Suggest(max, sellable, packSize).Should().Be((units, packs));

    [Theory] // US-04-16-AC1, VR-04-019
    [InlineData(30, 120, true)]
    [InlineData(0, 1, true)]
    [InlineData(50, 40, false)]
    [InlineData(40, 40, false)]
    [InlineData(-1, 40, false)]
    [InlineData(1, 1_000_001, false)]
    [InlineData(null, 40, false)]
    [InlineData(1, null, false)]
    public void Levels_are_checked(int? min, int? max, bool valid) => Reorder.IsValid(min, max).Should().Be(valid);
}
