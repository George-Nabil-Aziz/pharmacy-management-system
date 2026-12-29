namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>What a prescription needs because of the prescription class of its medicines (FR-08-016, FR-08-020).</summary>
public static class ItemRequirements
{
    private const string PrescriptionOnly = "PrescriptionOnly";
    private const string Controlled = "Controlled";

    /// <param name="enforceForRxOnly">The setting <c>EnforcePrescriptionForRxOnly</c>; controlled medicines do not depend on it.</param>
    public static bool NeedsPatient(IEnumerable<string> prescriptionClasses, bool enforceForRxOnly)
        => prescriptionClasses.Any(c => c == Controlled || (enforceForRxOnly && c == PrescriptionOnly));

    /// <param name="requiredForAll">The setting <c>RequireAttachmentForVerification</c>.</param>
    public static bool NeedsAttachment(IEnumerable<string> prescriptionClasses, bool requiredForAll)
        => requiredForAll || HasControlled(prescriptionClasses);

    public static bool HasControlled(IEnumerable<string> prescriptionClasses) => prescriptionClasses.Contains(Controlled);
}
