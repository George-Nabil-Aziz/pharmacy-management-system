namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>Result of the malware scan of an attachment (FR-08-012).</summary>
public static class ScanStatus
{
    public const string Pending = "Pending";
    public const string Clean = "Clean";
    public const string Infected = "Infected";
    public const string ScanFailed = "ScanFailed";

    /// <summary>Uploaded while no scanner was configured.</summary>
    public const string NotScanned = "NotScanned";

    /// <summary>
    /// The status that counts now. When a scanner is configured, files from the time without one wait for their scan like new files.
    /// </summary>
    public static string Current(string stored, bool scannerEnabled) => stored == NotScanned && scannerEnabled ? Pending : stored;

    /// <summary>The file may be opened and counts as evidence. Expects the result of <see cref="Current"/>.</summary>
    public static bool IsUsable(string status) => status is Clean or NotScanned;
}
