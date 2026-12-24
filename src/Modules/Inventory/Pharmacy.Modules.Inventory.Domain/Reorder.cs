namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>Reorder levels in base units (BR-04-025, VR-04-019).</summary>
public static class Reorder
{
    public static bool IsValid(int? min, int? max) => min >= 0 && max > min && max <= BatchStock.MaxQuantity;

    /// <summary>What to order to reach the maximum, in base units and in whole packs.</summary>
    public static (int Units, int Packs) Suggest(int max, long sellable, int packSize)
    {
        var units = (int)Math.Max(0, max - sellable);
        return (units, (units + packSize - 1) / packSize);
    }
}
