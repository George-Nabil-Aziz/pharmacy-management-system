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

    [Fact] // The rounded pack is above the rest only while the packs before it are there
    public void A_whole_pack_counts_completely_after_a_void()
    {
        Item(30, 56).Free.Should().Be(0);
        (Item(30, 28).Free, Item(30, 28).Remaining).Should().Be((2, 2)); // the first of two packs was voided
        Item(30, 28, (30, 30, 0, true)).SubstituteUnits.Should().Be(2);

        // 10 are 20 of the substitute, in packs of 14: one is left of two.
        (Item(10, 0, (10, 20, 14, true)).Free, Item(10, 0, (10, 20, 14, true)).Remaining).Should().Be((3, 3));
        Item(10, 14, (10, 10, 5, true)).SubstituteUnits.Should().Be(0, "a rounded pack of the prescribed medicine leaves nothing for the substitute");

        // 5 of 15, and two packs for the other 10; then the 5 come back. The patient has 28 of the substitute, which are 14.
        (Item(15, 0, (10, 20, 28, true)).Free, Item(15, 0, (10, 20, 28, true)).Remaining).Should().Be((1, 1));
    }

    private sealed record Gift(Guid? Substitution, int Quantity);

    /// <summary>The balance as the database counts it: from what was given and not voided.</summary>
    private static ItemBalance Count(ItemBalance item, IReadOnlyCollection<Gift> gifts) => item with
    {
        Directly = gifts.Where(g => g.Substitution is null).Sum(g => g.Quantity),
        Substitutions = [.. item.Substitutions.Select(s => s with { Dispensed = gifts.Where(g => g.Substitution == s.Id).Sum(g => g.Quantity) })],
    };

    [Fact] // Sales with and without whole packs, voids in any order, new decisions: what the patient holds is never too much without a rounded pack
    public void Whatever_is_given_and_taken_back_in_whichever_order()
    {
        var random = new Random(8_16);
        for (var run = 0; run < 5_000; run++)
        {
            var item = Item(random.Next(1, 40), 0);
            var gifts = new List<Gift>();
            decimal Held() => gifts.Where(g => g.Substitution is null).Sum(g => g.Quantity)
                + item.Substitutions.Sum(s => (decimal)gifts.Where(g => g.Substitution == s.Id).Sum(g => g.Quantity) * s.ItemQuantity / s.Quantity);

            for (var step = 0; step < 40 || item.Remaining > 0; step++)
            {
                step.Should().BeLessThan(1_000, "something remains, so something can be given");
                if (step < 40 && gifts.Count > 0 && random.Next(3) == 0)
                {
                    gifts.RemoveAt(random.Next(gifts.Count));
                    item = Count(item, gifts).Settled();
                    continue;
                }

                if (item.Free > 0 && random.Next(5) == 0)
                {
                    item = item with { Substitutions = [.. item.Substitutions.Select(s => s with { IsActive = false }), new SubstitutionBalance(Guid.NewGuid(), Guid.NewGuid(), item.Free, random.Next(1, 40), 0, true)] };
                }

                var ofSubstitute = item.SubstituteUnits > 0 && (item.Free == 0 || random.Next(2) == 0);
                var available = ofSubstitute ? item.SubstituteUnits : item.Free;
                if (available == 0)
                {
                    item.Remaining.Should().Be(0, "something remains, so something can be given");
                    continue;
                }

                var rounded = random.Next(4) == 0;
                var quantity = rounded ? available + random.Next(1, 20) : random.Next(1, available + 1);
                gifts.Add(new Gift(ofSubstitute ? item.Active!.Id : null, quantity));
                item = item.After(ofSubstitute ? 0 : quantity, ofSubstitute ? quantity : 0);
                Count(item, gifts).Should().BeEquivalentTo(item, "the calculation of the sale and of the database agree");
                if (!rounded)
                {
                    Held().Should().BeLessThanOrEqualTo(item.Prescribed);
                }
            }
        }
    }
}
