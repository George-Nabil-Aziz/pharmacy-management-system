namespace Pharmacy.Modules.Patients.Domain;

/// <summary>What two records of one person say together after a merge (US-07-15). When they disagree, the more careful answer counts.</summary>
public static class MergeRules
{
    private const string Granted = "Granted", Withdrawn = "Withdrawn";

    /// <summary>
    /// The consent of the patient who remains: agreed only when both records say so (FR-07-037). Null when nobody was ever asked. One
    /// record that was never asked is no agreement, so together with an agreement it counts as not agreed, and the patient is asked again.
    /// </summary>
    public static string? Consent(string? target, string? source)
        => target == Granted && source == Granted ? Granted : target is null && source is null ? null : Withdrawn;

    /// <summary>"No known allergies" stays only when both records say so.</summary>
    /// <param name="hasActive">The two records together have an active allergy.</param>
    public static string AllergyStatus(string target, string source, bool hasActive)
        => hasActive ? "HasAllergies" : target == source && target == "NoKnownAllergies" ? target : "Unknown";
}
