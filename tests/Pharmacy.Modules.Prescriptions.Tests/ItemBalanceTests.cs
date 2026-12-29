using FluentAssertions;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Tests;

/// <summary>US-08-16, BR-08-009: a prescribed medicine and its substitute share the rest of an item.</summary>
public class ItemBalanceTests
{
    private static ItemBalance Item(int prescribed, int directly, params (int For, int Quantity, int Dispensed, bool Active)[] substitutions)
        => new(prescribed, directly, [.. substitutions.Select(s => new SubstitutionBalance(Guid.NewGuid(), Guid.NewGuid(), s.For, s.Quantity, s.Dispensed, s.Active))]);

    [Theory] // US-08-16 edge case: proportional, rounded down, complete with the last unit
    [InlineData(20, 20, 0, 20, 20)]
    [InlineData(20, 20, 15, 5, 5)]
    [InlineData(10, 20, 5, 8, 15)] // half as strong: 5 of 20 are 2.5 of 10
    [InlineData(10, 20, 20, 0, 0)]
    [InlineData(30, 10, 9, 3, 1)] // three times as strong
    [InlineData(7, 3, 1, 5, 2)]
    public void A_substitute_counts_in_proportion(int prescribed, int quantity, int dispensed, int remaining, int units)
    {
        var item = Item(prescribed, 0, (prescribed, quantity, dispensed, true));
        (item.Remaining, item.SubstituteUnits).Should().Be((remaining, units));
    }

    [Fact]
    public void A_broken_unit_is_never_given_a_second_time()
    {
        // 1 of 2 half tablets for the only tablet: the prescription still shows it, but the tablet itself can no longer be given.
        var item = Item(1, 0, (1, 2, 1, true));
        (item.Remaining, item.Free, item.SubstituteUnits).Should().Be((1, 0, 1));

        Item(10, 0, (10, 20, 5, true)).Free.Should().Be(7);
        Item(10, 7, (10, 20, 5, true)).SubstituteUnits.Should().Be(1, "the third tablet was begun and can be completed");
        Item(10, 0, (10, 20, 5, false)).Remaining.Should().Be(7, "an ended substitution is rounded up");
    }

    [Fact]
    public void A_substitution_ends_when_nothing_more_can_be_given_of_it()
    {
        // 2 units cover 3 tablets. 1 was given, then 1 tablet: the other unit would be half a tablet too much.
        var after = Item(3, 0, (3, 2, 1, true)).After(directly: 1, substitute: 0);
        (after.Active, after.Remaining, after.Free).Should().Be((null, 0, 0));

        Item(20, 0, (20, 20, 10, true)).After(0, 10).Active.Should().NotBeNull("it was given completely, and a void must be able to give it back");
    }

    [Fact] // Every order of giving, for all small quantities: never more than prescribed, and never stuck
    public void Whatever_is_given_in_whichever_order_the_sum_is_exactly_what_was_prescribed()
    {
        var random = new Random(8_16);
        for (var run = 0; run < 5_000; run++)
        {
            var item = Item(random.Next(1, 40), 0);
            for (var step = 0; item.Remaining > 0; step++)
            {
                step.Should().BeLessThan(500);
                if (item.Active is null && item.Free > 0 && random.Next(3) == 0)
                {
                    item = item with { Substitutions = [.. item.Substitutions, new SubstitutionBalance(Guid.NewGuid(), Guid.NewGuid(), item.Free, random.Next(1, 40), 0, true)] };
                }

                var units = item.SubstituteUnits;
                if (units > 0 && random.Next(2) == 0) item = item.After(0, random.Next(1, units + 1));
                else if (item.Free > 0) item = item.After(random.Next(1, item.Free + 1), 0);
                else units.Should().BePositive("something remains, so something can be given");

                (item.Directly + item.Substitutions.Sum(s => (decimal)s.Dispensed * s.ItemQuantity / s.Quantity)).Should().BeLessThanOrEqualTo(item.Prescribed);
                (item.Directly + item.Substitutions.Sum(s => s.Counted) + item.Remaining).Should().Be(item.Prescribed);
            }
        }
    }
}
