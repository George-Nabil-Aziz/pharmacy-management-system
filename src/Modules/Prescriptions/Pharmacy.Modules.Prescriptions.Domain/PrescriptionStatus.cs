namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>The status lifecycle of a prescription (SPEC-08 §7.1).</summary>
public static class PrescriptionStatus
{
    public const string Draft = "Draft";
    public const string PendingVerification = "PendingVerification";
    public const string Verified = "Verified";
    public const string PartiallyDispensed = "PartiallyDispensed";
    public const string FullyDispensed = "FullyDispensed";
    public const string Cancelled = "Cancelled";
    public const string Expired = "Expired";

    public static IReadOnlyList<string> All { get; } = [Draft, PendingVerification, Verified, PartiallyDispensed, FullyDispensed, Cancelled, Expired];

    /// <summary>Not finished: it can be cancelled, and it expires after its last valid day (FR-08-026, FR-08-027).</summary>
    public static bool IsOpen(string status) => status is Draft or PendingVerification or Verified or PartiallyDispensed;

    /// <summary>Header and items may change (FR-08-007). A verified prescription then goes back to <see cref="PendingVerification"/>.</summary>
    public static bool CanEdit(string status) => status is Draft or PendingVerification or Verified;

    /// <summary>Something was dispensed, so header and items are final (BR-08-011).</summary>
    public static bool IsDispensed(string status) => status is PartiallyDispensed or FullyDispensed;

    /// <summary>Attachments may be added, also as further evidence after verification (FR-08-014).</summary>
    public static bool CanAttach(string status) => status is not (Cancelled or Expired);
}
