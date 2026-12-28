using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Tests;

/// <summary><c>pricing-vectors.json</c> holds the examples, so the web cart can be tested with the same numbers (US-06-03-AC5).</summary>
public sealed class PricingCalculatorTests
{
    private sealed record ExpectedLine(decimal Gross, decimal LineDiscount, decimal InvoiceDiscountShare, decimal DiscountExTax, decimal Net, decimal Tax, decimal Total);

    private sealed record ExpectedCart(IReadOnlyList<ExpectedLine> Lines, decimal Gross, decimal LineDiscounts, decimal InvoiceDiscount, decimal Net, decimal Tax, decimal Total, decimal DiscountPercent);

    private sealed record PricingVector(string Name, bool PricesIncludeTax, IReadOnlyList<CartLine> Lines, Discount? InvoiceDiscount, ExpectedCart Expected);

    private sealed record OverrideVector(Guid CartId, decimal ApprovedPercent, string Text, string Hash);

    private sealed record VoidVector(Guid SaleId, string Text, string Hash);

    private sealed record VectorFile(IReadOnlyList<PricingVector> Pricing, IReadOnlyList<OverrideVector> DiscountOverride, IReadOnlyList<VoidVector> SaleVoidOverride);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly VectorFile Vectors = JsonSerializer.Deserialize<VectorFile>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "pricing-vectors.json")), Json)!;

    public static TheoryData<string> PricingNames => [.. Vectors.Pricing.Select(v => v.Name)];

    private static CartLine Line(decimal price, int quantity = 1, Discount? discount = null, decimal rate = 0) => new([new PricePart(price, quantity)], rate, discount);

    private static Discount Percent(decimal value) => new(DiscountType.Percent, value);

    private static Discount Amount(decimal value) => new(DiscountType.Amount, value);

    private static PricedCart Price(IReadOnlyList<CartLine> lines, Discount? invoice = null, bool inclusive = false) => PricingCalculator.Calculate(lines, invoice, inclusive).Value!;

    [Theory] // TS-06-024, TS-06-025, TS-06-028, TS-06-029
    [MemberData(nameof(PricingNames))]
    public void The_examples_are_calculated_to_the_piaster(string name)
    {
        var vector = Vectors.Pricing.Single(v => v.Name == name);

        var cart = Price(vector.Lines, vector.InvoiceDiscount, vector.PricesIncludeTax);

        cart.Should().BeEquivalentTo(vector.Expected, o => o.WithStrictOrdering());
    }

    [Theory] // VR-06-009, VR-06-010
    [InlineData(DiscountType.Percent, "100.01", false)]
    [InlineData(DiscountType.Percent, "-1", false)]
    [InlineData(DiscountType.Percent, "5.001", false)]
    [InlineData(DiscountType.Percent, "0", true)]
    [InlineData(DiscountType.Percent, "100", true)]
    [InlineData(DiscountType.Amount, "0", false)]
    [InlineData(DiscountType.Amount, "0.005", false)]
    [InlineData(DiscountType.Amount, "10.01", false)]
    [InlineData(DiscountType.Amount, "10.00", true)]
    public void Impossible_discounts_are_refused_on_a_line_and_on_the_invoice(DiscountType type, string value, bool possible)
    {
        var discount = new Discount(type, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture));

        var onLine = PricingCalculator.Calculate([Line(1), Line(10, discount: discount)], null, false);
        var onInvoice = PricingCalculator.Calculate([Line(10)], discount, false);

        onLine.IsSuccess.Should().Be(possible);
        onInvoice.IsSuccess.Should().Be(possible);
        if (!possible)
        {
            onLine.Error!.FieldErrors.Should().ContainKey("lines[1].discount");
            onInvoice.Error!.FieldErrors.Should().ContainKey("invoiceDiscount");
        }
    }

    [Fact] // VR-06-011: at most what is left after the line discounts
    public void The_invoice_discount_is_limited_to_the_net_of_the_lines()
    {
        PricingCalculator.Calculate([Line(10, discount: Amount(4))], Amount(6), false).IsSuccess.Should().BeTrue();
        PricingCalculator.Calculate([Line(10, discount: Amount(4))], Amount(6.01m), false).IsSuccess.Should().BeFalse();
    }

    [Theory] // BR-06-008: the largest line alone could not take the whole rounding difference
    [InlineData("0.99")]
    [InlineData("1.01")]
    public void Many_small_lines_never_get_a_negative_share_or_net(string discount)
    {
        var amount = decimal.Parse(discount, System.Globalization.CultureInfo.InvariantCulture);

        var cart = Price([.. Enumerable.Repeat(Line(0.01m), 200)], Amount(amount));

        cart.Lines.Should().OnlyContain(l => l.InvoiceDiscountShare >= 0 && l.Net >= 0);
        cart.Lines.Sum(l => l.InvoiceDiscountShare).Should().Be(amount);
    }

    [Theory] // BR-06-009
    [InlineData(5, 0, "5")] // 5% of 171.10 is rounded up to 8.56, but it is still 5%
    [InlineData(5, 5, "9.75")]
    [InlineData(0, 100, "100")]
    [InlineData(4, 100, "100")]
    public void The_limit_applies_to_the_percentage_as_given(int line, int invoice, string expected)
        => Price([Line(171.10m, discount: Percent(line)), Line(0.10m, discount: Percent(line))], Percent(invoice)).DiscountPercent
            .Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Fact] // BR-06-009: a small line with a high discount counts, and the percentage to approve is rounded up
    public void The_highest_percentage_of_a_line_or_the_sale_counts()
    {
        Price([Line(1000), Line(10, discount: Percent(30))]).DiscountPercent.Should().Be(30);
        Price([Line(171.10m, discount: Amount(8.56m))]).DiscountPercent.Should().Be(5.01m);
        Price([Line(200)], Amount(10)).DiscountPercent.Should().Be(5);
    }

    [Fact] // TS-06-032, US-06-06-AC5
    public void The_highest_role_limit_applies_and_unknown_roles_have_none()
    {
        var limits = new Dictionary<string, decimal> { ["CASHIER"] = 5, ["PHARMACIST"] = 10 };

        DiscountLimits.For(["CASHIER", "PHARMACIST"], limits).Should().Be(10);
        DiscountLimits.For(["CUSTOM"], limits).Should().Be(0);
        DiscountLimits.For([], limits).Should().Be(0);
        DiscountLimits.For(["CASHIER"], limits, customRolePercent: 7).Should().Be(7); // US-01-09
    }

    [Fact] // US-06-07: the POS computes the same hash
    public void The_override_hash_matches_the_test_vectors()
    {
        Vectors.DiscountOverride.Should().NotBeEmpty();
        foreach (var vector in Vectors.DiscountOverride)
        {
            DiscountOverrideContext.Text(vector.CartId, vector.ApprovedPercent).Should().Be(vector.Text);
            DiscountOverrideContext.Hash(vector.CartId, vector.ApprovedPercent).Should().Be(vector.Hash);
        }
    }

    [Fact] // US-06-20: the same for a void
    public void The_void_hash_matches_the_test_vectors()
    {
        Vectors.SaleVoidOverride.Should().NotBeEmpty();
        foreach (var vector in Vectors.SaleVoidOverride)
        {
            SaleOverrideContext.VoidText(vector.SaleId).Should().Be(vector.Text);
            SaleOverrideContext.Hash(vector.Text).Should().Be(vector.Hash);
        }
    }

    [Fact] // BR-06-007, BR-06-008: holds for every cart
    public void Generated_carts_always_add_up_exactly()
    {
        var random = new Random(606);
        for (var run = 0; run < 5_000; run++)
        {
            // Small prices make rounding differences large compared to the lines.
            var highest = random.Next(3) switch { 0 => 200, 1 => 100_000, _ => 10_000_000 };
            CartLine[] lines = [.. Enumerable.Range(0, random.Next(1, 40)).Select(_ => RandomLine(random, highest))];
            var lineNet = Price(lines).Net;
            var invoice = RandomDiscount(random, lineNet);

            foreach (var inclusive in new[] { false, true })
            {
                var cart = Price(lines, invoice, inclusive);
                var because = $"run {run}, inclusive {inclusive}";

                cart.Lines.Should().HaveCount(lines.Sum(l => l.Parts.Count), because);
                Assert.True(cart.Lines.All(l =>
                    l.LineDiscount >= 0 && l.InvoiceDiscountShare >= 0 && l.Net >= 0 && l.Tax >= 0 && l.DiscountExTax >= 0
                    && l.Net + l.Tax == l.Total
                    && l.Gross - l.LineDiscount - l.InvoiceDiscountShare == (inclusive ? l.Total : l.Net)
                    && new[] { l.Gross, l.LineDiscount, l.InvoiceDiscountShare, l.DiscountExTax, l.Net, l.Tax, l.Total }.All(a => decimal.Round(a, 2) == a)), because);
                Assert.Equal(cart.InvoiceDiscount, cart.Lines.Sum(l => l.InvoiceDiscountShare));
                Assert.Equal(cart.LineDiscounts, cart.Lines.Sum(l => l.LineDiscount));
                Assert.Equal(cart.Total, cart.Lines.Sum(l => l.Total));
                Assert.Equal(cart.Total, cart.Net + cart.Tax);
                Assert.Equal(cart.Gross - cart.LineDiscounts - cart.InvoiceDiscount, inclusive ? cart.Total : cart.Net);
                Assert.InRange(cart.DiscountPercent, 0, 100);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Discount is { Type: DiscountType.Amount } amount)
                    {
                        Assert.Equal(amount.Value, cart.Lines.Where(l => l.CartLine == i).Sum(l => l.LineDiscount));
                    }
                }
            }
        }
    }

    private static CartLine RandomLine(Random random, int highestPrice)
    {
        PricePart[] parts = [.. Enumerable.Range(0, random.Next(10) == 0 ? 2 : 1).Select(_ => new PricePart(random.Next(1, highestPrice) / 10_000m, random.Next(1, 30)))];
        var gross = parts.Sum(p => decimal.Round(p.UnitPrice * p.Quantity, 2, MidpointRounding.AwayFromZero));
        return new CartLine(parts, random.Next(3) switch { 0 => 0, 1 => 14, _ => random.Next(0, 10_001) / 100m }, RandomDiscount(random, gross));
    }

    private static Discount? RandomDiscount(Random random, decimal highest) => random.Next(4) switch
    {
        0 => Percent(random.Next(0, 10_001) / 100m),
        1 when highest >= 0.01m => Amount(decimal.Round(1 + ((decimal)random.NextDouble() * ((highest * 100) - 1))) / 100),
        2 when highest >= 0.01m && random.Next(5) == 0 => Amount(highest),
        _ => null,
    };
}
