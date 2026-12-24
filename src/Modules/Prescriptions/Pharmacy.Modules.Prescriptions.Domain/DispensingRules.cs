namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>How much may be dispensed, and the status that follows from it (BR-08-009, BR-08-010).</summary>
public static class DispensingRules
{
    public const string PackRounding = "PackRounding";
    public const string QuantityExceedsRemaining = "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING";
    public const string RoundingReasonRequired = "PRESCRIPTIONS.ROUNDING_REASON_REQUIRED";

    /// <summary>
    /// More than the rest is possible only when the pack cannot be split and the rest is not a number of whole packs: then the
    /// last pack may go beyond it, by less than one pack and with a reason (FR-08-033).
    /// </summary>
    /// <param name="requested">Base units of all lines for the item together.</param>
    /// <returns>The code of the refusal, or else what is dispensed above the rest.</returns>
    public static (string? Refusal, int Excess) CheckQuantity(int requested, int remaining, int packSize, bool allowSplitPack, bool hasRoundingReason)
    {
        var excess = Math.Max(0, requested - remaining);
        return excess == 0 ? (null, 0)
            : allowSplitPack || remaining % packSize == 0 || excess >= packSize ? (QuantityExceedsRemaining, 0)
            : hasRoundingReason ? (null, excess)
            : (RoundingReasonRequired, 0);
    }

    /// <param name="current">A cancelled or expired prescription stays what it is (FR-08-037).</param>
    /// <param name="items">Dispensed and remaining base units of every item that was not removed.</param>
    public static string StatusAfter(string current, IReadOnlyCollection<(int Dispensed, int Remaining)> items)
        => current is PrescriptionStatus.Cancelled or PrescriptionStatus.Expired ? current
            : items.All(i => i.Remaining == 0) ? PrescriptionStatus.FullyDispensed
            : items.Any(i => i.Dispensed > 0) ? PrescriptionStatus.PartiallyDispensed
            : PrescriptionStatus.Verified;
}
