using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

public sealed class SupplierAnalysisTests
{
    private static readonly (Guid S1, Guid S2) Suppliers = (new Guid("00000000-0000-0000-0000-000000000001"), new Guid("00000000-0000-0000-0000-000000000002"));

    private static PriceLine Line(Guid supplier, int day, int paid, decimal net, int bonus = 0, int packSize = 10, int invoiced = 0, decimal invoicedNet = 0, Guid? receipt = null)
        => new(supplier, receipt ?? Guid.NewGuid(), new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.Zero), paid, bonus, packSize, net, invoiced, invoicedNet);

    [Fact] // US-05-24-AC1, TS-05-101: the numbers of the criterion
    public void The_average_is_weighted_with_the_packs()
    {
        var (s1, s2) = Suppliers;
        var prices = SupplierPrice.Compare([Line(s1, 2, 20, 2400m), Line(s1, 1, 10, 1000m), Line(s2, 3, 5, 450m)]);

        prices.Select(p => p.SupplierId).Should().Equal(s2, s1);
        var first = prices[1];
        (first.AveragePackPrice, first.UnitCost, first.BonusRatio, first.ReceiptCount).Should().Be((113.33m, 11.3333m, 0m, 2));
        (first.LastPackPrice, first.LowestPackPrice, first.HighestPackPrice).Should().Be((120m, 100m, 120m), "the last one by date, not by the order of the lines");
        (prices[0].AveragePackPrice, prices[0].UnitCost).Should().Be((90m, 9m));
    }

    [Fact] // US-05-24-AC1, FR-05-054: a bonus makes the unit cheaper, not the pack
    public void Free_packs_lower_the_unit_cost_only()
    {
        var receipt = Guid.NewGuid();
        var price = SupplierPrice.Compare([Line(Suppliers.S1, 1, 10, 1000m, bonus: 2, receipt: receipt), Line(Suppliers.S1, 1, 0, 0m, bonus: 1, receipt: receipt)]).Single();
        (price.AveragePackPrice, price.UnitCost, price.BonusRatio, price.ReceiptCount, price.LowestPackPrice).Should().Be((100m, 7.6923m, 0.3m, 1, 100m));

        var free = SupplierPrice.Compare([Line(Suppliers.S1, 1, 0, 0m, bonus: 1)]).Single();
        (free.LastPackPrice, free.AveragePackPrice, free.BonusRatio, free.UnitCost).Should().Be((null, null, null, 0m));
    }

    [Fact] // US-05-24-AC1, FR-05-054: posted invoice lines
    public void An_invoice_decides_the_price_of_its_packs()
    {
        // 10 packs came for 100.00 each; the invoice has 4 of them for 110.00 each.
        var price = SupplierPrice.Compare([Line(Suppliers.S1, 1, 10, 1000m, invoiced: 4, invoicedNet: 440m)]).Single();
        (price.AveragePackPrice, price.UnitCost).Should().Be((104m, 10.4m));
    }

    [Fact] // US-05-24-AC2, TS-05-102
    public void Nothing_bought_gives_an_empty_comparison() => SupplierPrice.Compare([]).Should().BeEmpty();

    [Theory] // US-05-23-AC1, AC2, TS-05-097, TS-05-098
    [InlineData(1, 2, "50.0")]
    [InlineData(18, 20, "90.0")]
    [InlineData(90, 1800, "5.0")]
    [InlineData(1, 8, "12.5")]
    [InlineData(1, 2000, "0.1")] // 0.05 is rounded away from zero
    [InlineData(-1, 3, "-33.3")]
    [InlineData(0, 0, null)]
    [InlineData(5, 0, null)]
    public void A_rate_has_one_decimal_and_is_missing_without_a_base(int part, int whole, string? percent)
        => SupplierPerformance.Percent(part, whole).Should().Be(percent is null ? null : decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture));
}
