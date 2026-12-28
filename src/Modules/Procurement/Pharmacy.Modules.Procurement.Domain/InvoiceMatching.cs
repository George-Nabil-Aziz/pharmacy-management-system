namespace Pharmacy.Modules.Procurement.Domain;

/// <param name="VariancePercent">The largest difference, positive when the invoice is dearer; null when it cannot be expressed.</param>
/// <param name="Difference">What is beyond the tolerance: <c>Price</c>, <c>Discount</c> or <c>Both</c>; null when nothing is.</param>
public sealed record LineMatch(decimal? VariancePercent, string? Difference)
{
    public bool IsFlagged => Difference is not null;
}

/// <summary>Compares a supplier invoice with what was received and ordered (FR-05-039). A difference of exactly the tolerance is accepted.</summary>
public static class InvoiceMatching
{
    /// <summary>What <c>price_variance_percent</c> can hold.</summary>
    private const decimal MaxPercent = 9_999_999.99m;

    private sealed record Comparison(decimal? Percent, bool IsFlagged);

    /// <summary>Compares the cost per pack, and the cost after the discount of the line, so that a discount the supplier left out is found.</summary>
    /// <param name="orderCost">Null when the goods were received without a purchase order. An order has no discount.</param>
    public static LineMatch Line(decimal invoiceCost, decimal invoiceDiscountPercent, decimal receiptCost, decimal receiptDiscountPercent, decimal? orderCost, decimal tolerancePercent)
    {
        List<Comparison> prices = [Compare(invoiceCost, receiptCost, tolerancePercent)];
        if (orderCost is not null)
        {
            prices.Add(Compare(invoiceCost, orderCost.Value, tolerancePercent));
        }

        // With the same discount both comparisons with the receipt are the same, and the difference is one of the price.
        var net = invoiceDiscountPercent == receiptDiscountPercent ? null
            : Compare(invoiceCost * (100 - invoiceDiscountPercent), receiptCost * (100 - receiptDiscountPercent), tolerancePercent);
        List<Comparison> all = net is null ? prices : [.. prices, net];
        var largest = all.Any(c => c.Percent is null) ? null : all.MaxBy(c => Math.Abs(c.Percent!.Value))!.Percent;
        var difference = (prices.Any(c => c.IsFlagged), net is { IsFlagged: true }) switch
        {
            (true, true) => "Both",
            (true, false) => "Price",
            (false, true) => "Discount",
            _ => null,
        };
        return new LineMatch(largest is null || Math.Abs(largest.Value) > MaxPercent ? null : decimal.Round(largest.Value, 2, MidpointRounding.AwayFromZero), difference);
    }

    public static bool IsTotalFlagged(decimal statedTotal, decimal computedTotal, decimal tolerance) => Math.Abs(statedTotal - computedTotal) > tolerance;

    private static Comparison Compare(decimal invoiceCost, decimal expectedCost, decimal tolerancePercent)
    {
        var difference = invoiceCost - expectedCost;
        // Without a division, so that rounding never decides.
        var flagged = Math.Abs(difference) * 100 > tolerancePercent * expectedCost;
        return new Comparison(expectedCost != 0 ? difference / expectedCost * 100 : difference == 0 ? 0 : null, flagged);
    }
}
