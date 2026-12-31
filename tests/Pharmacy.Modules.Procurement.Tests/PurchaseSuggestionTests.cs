using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

public sealed class PurchaseSuggestionTests
{
    [Theory] // US-05-22-AC1, AC2, FR-05-052, TS-05-093
    [InlineData(60, 120, 30, 20, 10, 7)] // the example of the criterion
    [InlineData(60, 120, 40, 20, 10, 6)] // exactly the minimum
    [InlineData(60, 120, 41, 20, 10, null)]
    [InlineData(60, 121, 0, 0, 10, 13)]
    [InlineData(60, 120, 30, 90, 10, null)] // enough is on order
    [InlineData(0, 1, 0, 0, 100, 1)]
    public void Whole_packs_up_to_the_maximum(int min, int max, long sellable, long onOrder, int packSize, int? packs)
        => PurchaseSuggestion.Packs(min, max, sellable, onOrder, packSize).Should().Be(packs);
}
