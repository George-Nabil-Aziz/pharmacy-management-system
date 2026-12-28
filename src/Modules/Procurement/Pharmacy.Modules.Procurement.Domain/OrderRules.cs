using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>Calculations of purchase orders.</summary>
public static class OrderRules
{
    /// <summary>Expected amount of a line, without tax (FR-05-027).</summary>
    public static decimal LineAmount(int orderedPacks, decimal expectedUnitCostPerPack) => Money.Of(orderedPacks * expectedUnitCostPerPack).RoundToDocument().Amount;

    /// <summary>The most paid packs that may be received for a line in all (FR-05-034).</summary>
    public static int MostPacks(int orderedPacks, decimal tolerancePercent) => (int)decimal.Floor(orderedPacks * (1 + (tolerancePercent / 100)));

    /// <summary>How much more a pack costs than expected, in percent with 2 decimals; negative when it is cheaper.</summary>
    public static decimal PriceDifferencePercent(decimal unitCostPerPack, decimal expectedUnitCostPerPack)
        => Money.Of((unitCostPerPack - expectedUnitCostPerPack) * 100 / expectedUnitCostPerPack).RoundToDocument().Amount;
}
