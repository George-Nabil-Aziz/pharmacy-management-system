using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>
/// The amounts of a goods receipt line, without tax (FR-05-010). Bonus packs are free, so the net amount is spread over all
/// received units (A-16, BR-05-005).
/// <para>
/// The unit cost has 4 decimals, so units × unit cost may differ from <see cref="Net"/> by at most 0.00005 per unit. SPEC-05
/// E-13 accepts this difference: <see cref="Net"/> is what the supplier is owed, the unit cost is what the stock is valued
/// with, and the difference is not posted anywhere. Example: 10 + 1 packs of 3 at 12.3333 are 123.33 net and 33 units at
/// 3.7373, which is 123.3309.
/// </para>
/// </summary>
public sealed record ReceiptLineAmounts(decimal Gross, decimal Discount, decimal Net, int BaseUnits, decimal UnitCost)
{
    /// <summary>The caller has checked the input: at least one pack, and a number of units that Inventory accepts.</summary>
    public static ReceiptLineAmounts Calculate(int paidPacks, int bonusPacks, decimal unitCostPerPack, decimal discountPercent, int packSize)
    {
        var gross = Money.Of(paidPacks * unitCostPerPack).RoundToDocument();
        var discount = Money.Of(gross.Amount * discountPercent / 100).RoundToDocument();
        var net = (gross - discount).Amount;
        var units = checked((paidPacks + bonusPacks) * packSize);
        return new ReceiptLineAmounts(gross.Amount, discount.Amount, net, units, Money.RoundUnit(net / units));
    }
}
