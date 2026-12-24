using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>When a second person has to agree to a stock correction (BR-04-013, BR-04-014).</summary>
public static class Approval
{
    /// <summary>Quantity times unit cost over all lines, whatever their direction, with 2 decimals.</summary>
    public static decimal ValueOf(IEnumerable<(int Quantity, decimal UnitCost)> lines) => Money.Of(lines.Sum(l => l.Quantity * l.UnitCost)).RoundToDocument().Amount;

    /// <summary>The threshold itself still needs no approval; a controlled medicine always does.</summary>
    public static bool IsRequired(decimal value, decimal threshold, bool hasControlledMedicine) => value > threshold || hasControlledMedicine;
}

/// <summary>Why stock is corrected (SPEC-04 §8.4). <c>TransitLoss</c> comes with transfers.</summary>
public static class AdjustmentReason
{
    /// <summary>The stock moves to a batch with the right number or expiry date.</summary>
    public const string Reclassification = "Reclassification";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = ["CountCorrection", "DataEntryError", "FoundStock", "TheftOrLoss", Reclassification, Other];
}
