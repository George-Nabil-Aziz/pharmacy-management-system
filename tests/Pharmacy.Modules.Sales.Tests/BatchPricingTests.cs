using FluentAssertions;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Tests;

public sealed class BatchPricingTests
{
    private static IReadOnlyList<BatchPart> Packs(int packSize, decimal packPrice, params (int Quantity, decimal? Price)[] batches) => BatchPricing.Split(true, packSize, packPrice, batches);

    private static PricedCart Price(IReadOnlyList<BatchPart> parts, Discount? discount = null) => PricingCalculator.Calculate([new CartLine([.. parts.Select(p => p.Price)], 14, discount)], null, false).Value!;

    [Fact] // Batches without an own price, or with the same price, stay one line, also when they split a pack
    public void One_price_stays_one_line()
    {
        var part = Packs(10, 90, (12, null), (8, 90)).Should().ContainSingle().Subject;

        (part.InPacks, part.QuantityBaseUnits, part.Price).Should().Be((true, 20, new PricePart(90, 2)));
        part.Batches.Should().Equal(0, 1);
    }

    [Fact] // US-06-12-AC5, BR-06-033: 20 units at 95 per pack and 10 at the branch price
    public void Base_units_are_split_by_price()
    {
        var parts = BatchPricing.Split(false, 10, 9, [(20, 95), (10, null)]);

        parts.Select(p => (p.InPacks, p.QuantityBaseUnits, p.Price)).Should().Equal((false, 20, new PricePart(9.5m, 20)), (false, 10, new PricePart(9, 10)));
        Price(parts).Gross.Should().Be(280);
    }

    [Fact]
    public void Whole_packs_stay_packs()
        => Packs(10, 90, (20, 95), (10, null)).Select(p => p.Price).Should().Equal(new PricePart(95, 2), new PricePart(90, 1));

    [Fact] // Equal prices are one part even when another price is between them, so 5 + 5 units are a pack again
    public void Batches_of_one_price_are_joined()
    {
        var parts = Packs(10, 90, (5, 95), (10, null), (5, 95));

        parts.Select(p => p.Price).Should().Equal(new PricePart(95, 1), new PricePart(90, 1));
        parts[0].Batches.Should().Equal(0, 2);
    }

    [Fact] // Two batches with different prices meet in the middle of a pack: base units, but at the exact share of the pack price
    public void A_pack_from_two_prices_is_sold_in_base_units_without_rounding_the_unit_price()
    {
        // 240 tablets of a 24-tablet pack at 100.00: 4.1667 a tablet would give 1000.01.
        var parts = Packs(24, 100, (239, null), (1, 124));
        var cart = Price(parts);

        parts.Select(p => (p.InPacks, p.QuantityBaseUnits)).Should().Equal((false, 239), (false, 1));
        cart.Lines.Select(l => (l.UnitPrice, l.Quantity, l.Gross)).Should().Equal((4.1667m, 239, 995.83m), (5.1667m, 1, 5.17m));
    }

    [Fact] // The calculated price of one pack in thirds adds up to the pack
    public void Shares_of_a_pack_add_up()
        => Price([new BatchPart(false, 1, new PricePart(10, 1, 3), [0]), new BatchPart(false, 2, new PricePart(10, 2, 3), [1])], new Discount(DiscountType.Amount, 1)).Net.Should().Be(9);
}
