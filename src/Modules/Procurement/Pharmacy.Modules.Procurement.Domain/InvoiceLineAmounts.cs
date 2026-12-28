using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>The amounts of a supplier invoice line (FR-05-037). The tax is calculated before the discount of the whole invoice.</summary>
public sealed record InvoiceLineAmounts(decimal Net, decimal Tax)
{
    public static InvoiceLineAmounts Calculate(int packs, decimal unitCostPerPack, decimal discountPercent, decimal taxRatePercent)
    {
        var gross = Money.Of(packs * unitCostPerPack).RoundToDocument();
        var net = gross - Money.Of(gross.Amount * discountPercent / 100).RoundToDocument();
        return new InvoiceLineAmounts(net.Amount, Money.Of(net.Amount * taxRatePercent / 100).RoundToDocument().Amount);
    }
}
