namespace Pharmacy.Modules.Sales.Domain;

/// <summary>The quantity with which an item of a prescription goes into the cart.</summary>
/// <param name="NeedsRounding">The pack holds more than what remains, so the pharmacist must accept <c>PackRounding</c>.</param>
public sealed record DispensingSuggestion(string Unit, int Quantity, bool NeedsRounding)
{
    /// <summary>
    /// What remains, at most what is in stock. A pack that cannot be split is given whole: as many as fit into the rest, or one
    /// more than fits when the rest is smaller than a pack (FR-08-033). Null when nothing can be dispensed now.
    /// </summary>
    /// <param name="remaining">Base units, like <paramref name="sellable"/>.</param>
    public static DispensingSuggestion? Of(int remaining, int sellable, int packSize, bool allowSplitPack)
    {
        var quantity = Math.Min(remaining, sellable);
        if (remaining == 0 || quantity == 0)
        {
            return null;
        }

        if (allowSplitPack)
        {
            return quantity % packSize == 0 ? new("Pack", quantity / packSize, false) : new("BaseUnit", quantity, false);
        }

        var packs = Math.Min(Math.Max(remaining / packSize, 1), sellable / packSize);
        return packs == 0 ? null : new("Pack", packs, packs * packSize > remaining);
    }
}
