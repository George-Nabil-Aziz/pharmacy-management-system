namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>What the pharmacist confirms when verifying a prescription, version 1 (FR-08-018).</summary>
public sealed record VerificationChecklist(bool PrescriberAndDateLegible, bool PatientIdentityMatches, bool AttachmentMatchesItems)
{
    public const int CurrentVersion = 1;

    /// <summary>The entries that are not confirmed. The attachment is compared only when there is one.</summary>
    public IReadOnlyList<string> Missing(bool hasAttachment)
    {
        var missing = new List<string>();
        if (!PrescriberAndDateLegible) missing.Add("prescriberAndDateLegible");
        if (!PatientIdentityMatches) missing.Add("patientIdentityMatches");
        if (hasAttachment && !AttachmentMatchesItems) missing.Add("attachmentMatchesItems");
        return missing;
    }
}
