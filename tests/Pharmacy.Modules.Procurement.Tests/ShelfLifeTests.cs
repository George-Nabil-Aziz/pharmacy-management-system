using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

public sealed class ShelfLifeTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);

    [Theory] // US-05-05-AC1, AC2, TS-05-022: the minimum itself is accepted, and 0 switches only the minimum off
    [InlineData("2026-11-08", 180, -1, ShelfLifeResult.Expired)]
    [InlineData("2026-11-09", 0, 0, ShelfLifeResult.Expired)]
    [InlineData("2026-11-10", 0, 1, ShelfLifeResult.Accepted)]
    [InlineData("2027-03-31", 180, 142, ShelfLifeResult.BelowMinimum)]
    [InlineData("2027-05-07", 180, 179, ShelfLifeResult.BelowMinimum)]
    [InlineData("2027-05-08", 180, 180, ShelfLifeResult.Accepted)]
    public void Remaining_days_decide(string expiry, int minimumDays, int remainingDays, ShelfLifeResult result)
    {
        var date = DateOnly.Parse(expiry, System.Globalization.CultureInfo.InvariantCulture);

        ShelfLife.RemainingDays(date, Today).Should().Be(remainingDays);
        ShelfLife.Check(date, Today, minimumDays).Should().Be(result);
    }
}
