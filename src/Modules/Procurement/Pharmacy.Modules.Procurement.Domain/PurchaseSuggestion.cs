namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>How much to order of a medicine (FR-05-052).</summary>
public static class PurchaseSuggestion
{
    /// <summary>
    /// Whole packs that bring the stock to the maximum, counting what is already on order; null while stock and orders are above the minimum.
    /// All quantities are base units.
    /// </summary>
    public static int? Packs(int min, int max, long sellable, long onOrder, int packSize)
    {
        var available = sellable + onOrder;
        return available > min ? null : (int)((max - available + packSize - 1) / packSize);
    }
}
