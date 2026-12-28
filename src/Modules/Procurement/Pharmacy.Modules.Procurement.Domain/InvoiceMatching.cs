namespace Pharmacy.Modules.Procurement.Domain;

/// <param name="VariancePercent">The larger difference, positive when the invoice is dearer; null when it cannot be expressed.</param>
public sealed record LineMatch(decimal? VariancePercent, bool IsFlagged);

/// <summary>Compares a supplier invoice with what was received and ordered (FR-05-039). A difference of exactly the tolerance is accepted.</summary>
public static class InvoiceMatching
{
    /// <summary>What <c>price_variance_percent</c> can hold.</summary>
    private const decimal MaxPercent = 9_999_999.99m;

    /// <summary>Compares the costs per pack, without the discounts.</summary>
    /// <param name="orderCost">Null when the goods were received without a purchase order.</param>
    public static LineMatch Line(decimal invoiceCost, decimal receiptCost, decimal? orderCost, decimal tolerancePercent)
    {
        var receipt = Compare(invoiceCost, receiptCost, tolerancePercent);
        if (orderCost is null)
        {
            return receipt;
        }

        var order = Compare(invoiceCost, orderCost.Value, tolerancePercent);
        var larger = receipt.VariancePercent is null || order.VariancePercent is null ? null
            : Math.Abs(order.VariancePercent.Value) > Math.Abs(receipt.VariancePercent.Value) ? order.VariancePercent : receipt.VariancePercent;
        return new LineMatch(larger, receipt.IsFlagged || order.IsFlagged);
    }

    public static bool IsTotalFlagged(decimal statedTotal, decimal computedTotal, decimal tolerance) => Math.Abs(statedTotal - computedTotal) > tolerance;

    private static LineMatch Compare(decimal invoiceCost, decimal expectedCost, decimal tolerancePercent)
    {
        var difference = invoiceCost - expectedCost;
        // Without a division, so that rounding never decides.
        var flagged = Math.Abs(difference) * 100 > tolerancePercent * expectedCost;
        var percent = expectedCost == 0 ? (difference == 0 ? 0 : null) : (decimal?)decimal.Round(difference / expectedCost * 100, 2, MidpointRounding.AwayFromZero);
        return new LineMatch(percent <= MaxPercent ? percent : null, flagged);
    }
}
