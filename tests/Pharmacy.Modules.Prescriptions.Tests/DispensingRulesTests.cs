using FluentAssertions;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Tests;

public class DispensingRulesTests
{
    [Theory] // US-08-12-AC4, AC7, BR-08-009, FR-08-033
    [InlineData(10, 30, 10, true, false, null, 0)]
    [InlineData(30, 30, 10, true, false, null, 0)]
    [InlineData(31, 30, 10, true, true, "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING", 0)] // the pack can be split, so there is no reason to round
    [InlineData(14, 6, 14, false, false, "PRESCRIPTIONS.ROUNDING_REASON_REQUIRED", 0)]
    [InlineData(14, 6, 14, false, true, null, 8)]
    [InlineData(28, 20, 14, false, true, null, 8)]
    [InlineData(28, 6, 14, false, true, "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING", 0)] // one pack too many
    [InlineData(28, 14, 14, false, true, "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING", 0)] // the rest is a whole pack
    [InlineData(14, 0, 14, false, true, "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING", 0)]
    public void A_line_is_at_most_the_rest_or_the_pack_around_it(int requested, int remaining, int packSize, bool split, bool reason, string? refusal, int excess)
        => DispensingRules.CheckQuantity(requested, remaining, packSize, split, reason).Should().Be((refusal, excess));

    [Fact] // BR-08-010, US-08-14-AC1, AC2
    public void The_status_follows_from_the_items()
    {
        DispensingRules.StatusAfter("Verified", [(true, 0), (true, 0)]).Should().Be("FullyDispensed");
        DispensingRules.StatusAfter("Verified", [(true, 0), (false, 30)]).Should().Be("PartiallyDispensed");
        DispensingRules.StatusAfter("FullyDispensed", [(false, 10), (false, 30)]).Should().Be("Verified");
        DispensingRules.StatusAfter("Expired", [(true, 0)]).Should().Be("Expired");
        DispensingRules.StatusAfter("Cancelled", [(false, 10)]).Should().Be("Cancelled");
    }
}
