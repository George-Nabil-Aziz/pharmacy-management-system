namespace Pharmacy.Modules.Inventory.Domain;

public static class PackQuantity
{
    /// <summary>Base units of a quantity entered as packs, loose units or both; null when it is not a valid quantity (VR-04-001).</summary>
    public static int? ToBaseUnits(int? packs, int? units, int packSize)
    {
        if (packs < 0 || units < 0)
        {
            return null;
        }

        var total = ((long)(packs ?? 0) * packSize) + (units ?? 0);
        return total is >= 1 and <= BatchStock.MaxQuantity ? (int)total : null;
    }
}
