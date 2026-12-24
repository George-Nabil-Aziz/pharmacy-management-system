namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>Result of the malware scan of an attachment (FR-08-012).</summary>
public static class ScanStatus
{
    /// <summary>
    /// The file may be opened and counts as evidence. <c>NotScanned</c> is included because no scanner exists yet (A-29,
    /// OD-G-01); take it out together with adding one.
    /// </summary>
    public static bool IsUsable(string status) => status is "Clean" or "NotScanned";
}
