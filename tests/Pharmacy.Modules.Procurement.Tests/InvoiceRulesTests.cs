using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

/// <summary>FR-05-037 … FR-05-039: amounts and matching of supplier invoices.</summary>
public sealed class InvoiceRulesTests
{
    [Theory] // US-05-13-AC1, TS-05-057; amounts by hand
    [InlineData(3, 100.00, 0, 14, 300.00, 42.00)]
    [InlineData(5, 100.00, 10, 14, 450.00, 63.00)]
    [InlineData(10, 12.3333, 0, 0, 123.33, 0.00)]
    [InlineData(1, 0.125, 0, 14, 0.13, 0.02)]      // half away from zero; 0.0182
    [InlineData(1, 0.50, 25, 14, 0.37, 0.05)]      // discount 0.125 -> 0.13; tax 0.0518
    [InlineData(3, 10.00, 100, 14, 0.00, 0.00)]
    public void Worked_examples(int packs, decimal cost, decimal discount, decimal rate, decimal net, decimal tax)
        => InvoiceLineAmounts.Calculate(packs, cost, discount, rate).Should().Be(new InvoiceLineAmounts(net, tax));

    [Fact] // SPEC-05 §18: rounding of random lines (BR-G-18)
    public void Random_lines_keep_the_rounding_rules()
    {
        var random = new Random(20261228);
        for (var i = 0; i < 20_000; i++)
        {
            var (packs, cost, percent, rate) = (random.Next(1, 500), random.Next(0, 10_000_000) / 10_000m, random.Next(0, 10_001) / 100m, random.Next(0, 10_001) / 100m);

            var line = InvoiceLineAmounts.Calculate(packs, cost, percent, rate);

            (decimal.Round(line.Net, 2), decimal.Round(line.Tax, 2)).Should().Be((line.Net, line.Tax));
            Math.Abs(line.Net - packs * cost * (1 - percent / 100)).Should().BeLessThanOrEqualTo(0.01m);
            Math.Abs(line.Tax - line.Net * rate / 100).Should().BeLessThanOrEqualTo(0.005m);
        }
    }

    [Theory] // US-05-14-AC1, TS-05-061: exactly the tolerance is accepted, and the unrounded difference decides
    [InlineData(102.0000, 100.0000, 2.00, 2.00, false)]
    [InlineData(102.0001, 100.0000, 2.00, 2.00, true)]
    [InlineData(98.0000, 100.0000, -2.00, 2.00, false)]
    [InlineData(97.9999, 100.0000, -2.00, 2.00, true)]
    [InlineData(100.0000, 100.0000, 0.00, 0.00, false)]
    [InlineData(100.0001, 100.0000, 0.00, 0.00, true)]
    [InlineData(0.0000, 50.0000, -100.00, 20.00, true)]
    public void The_cost_is_compared_with_the_receipt(decimal invoice, decimal receipt, decimal variance, decimal tolerance, bool flagged)
        => InvoiceMatching.Line(invoice, 0, receipt, 0, null, tolerance).Should().Be(new LineMatch(variance, flagged ? "Price" : null));

    [Theory] // FR-05-039, 3-way: the larger difference is shown, and either of them flags the line
    [InlineData(102.00, 100.00, 102.00, 2.00, false)]
    [InlineData(102.00, 100.00, 99.00, 3.03, true)]
    [InlineData(102.00, 102.00, 110.00, -7.27, true)]
    [InlineData(105.00, 100.00, 105.00, 5.00, true)]
    public void The_cost_is_also_compared_with_the_order(decimal invoice, decimal receipt, decimal order, decimal variance, bool flagged)
        => InvoiceMatching.Line(invoice, 0, receipt, 0, order, 2).Should().Be(new LineMatch(variance, flagged ? "Price" : null));

    [Theory] // FR-05-039 and the decision of 2026-12-28: the cost after the discount is compared too, with a tolerance of 2%
    [InlineData(100, 0, 100, 10, 11.11, "Discount")]     // left out: 100 instead of 90
    [InlineData(100, 5, 100, 10, 5.56, "Discount")]      // smaller: 95 instead of 90
    [InlineData(100, 15, 100, 10, -5.56, "Discount")]    // larger: 85 instead of 90
    [InlineData(100, 10, 100, 10, 0.0, null)]
    [InlineData(102, 10, 100, 10, 2.0, null)]              // the price, exactly at the tolerance, with the same discount
    [InlineData(102.0001, 10, 100, 10, 2.0, "Price")]
    [InlineData(100, 49, 100, 50, 2.0, null)]              // 51 instead of 50 is exactly 2%
    [InlineData(100, 48.99, 100, 50, 2.02, "Discount")]
    [InlineData(100, 51, 100, 50, -2.0, null)]
    [InlineData(90, 0, 100, 10, -10.0, "Price")]           // the same net price with another list price
    [InlineData(105, 0, 100, 10, 16.67, "Both")]         // dearer, and without the discount
    [InlineData(100, 0, 100, 100, null, "Discount")]     // received for nothing, and charged
    [InlineData(100, 100, 100, 100, 0.0, null)]
    [InlineData(100, 100, 100, 0, -100.0, "Discount")]     // charged nothing
    public void The_cost_after_the_discount_is_compared_with_the_receipt(double invoice, double invoiceDiscount, double receipt, double receiptDiscount, double? variance, string? difference)
        => InvoiceMatching.Line((decimal)invoice, (decimal)invoiceDiscount, (decimal)receipt, (decimal)receiptDiscount, null, 2).Should().Be(new LineMatch((decimal?)variance, difference));

    [Fact] // an order has no discount, so only the price is compared with it
    public void The_discount_is_not_compared_with_the_order()
        => InvoiceMatching.Line(100, 10, 100, 10, 100, 2).Should().Be(new LineMatch(0, null));

    [Fact]
    public void A_difference_that_no_percentage_can_express_is_still_flagged()
    {
        InvoiceMatching.Line(1, 0, 0, 0, null, 2).Should().Be(new LineMatch(null, "Price"));
        InvoiceMatching.Line(0, 0, 0, 0, null, 2).Should().Be(new LineMatch(0, null));
        InvoiceMatching.Line(1_000_000, 0, 0.0001m, 0, null, 2).Should().Be(new LineMatch(null, "Price"));
    }

    [Theory] // US-05-14-AC1
    [InlineData(343.00, 342.00, false)]
    [InlineData(343.01, 342.00, true)]
    [InlineData(341.00, 342.00, false)]
    [InlineData(340.99, 342.00, true)]
    public void The_total_may_differ_by_the_tolerance(decimal stated, decimal computed, bool flagged) => InvoiceMatching.IsTotalFlagged(stated, computed, 1).Should().Be(flagged);

    [Theory] // US-05-13-AC1, FR-05-038
    [InlineData(0, 5, "NotInvoiced")]
    [InlineData(3, 5, "PartiallyInvoiced")]
    [InlineData(5, 5, "FullyInvoiced")]
    [InlineData(0, 0, null)] // only free packs: there is nothing to invoice
    public void Status_of_invoicing(int invoiced, int paid, string? status) => InvoicingStatus.Of(invoiced, paid).Should().Be(status);
}
