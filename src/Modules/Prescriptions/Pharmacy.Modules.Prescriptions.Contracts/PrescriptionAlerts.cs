using System.Data.Common;

namespace Pharmacy.Modules.Prescriptions.Contracts;

/// <summary>A recorded allergy of the patient that concerns the medicine of an item (US-08-17). Decision support only (BR-08-013).</summary>
/// <param name="AlertKey">Names the alert in an acknowledgement. Another allergy, a change of the allergy, or another medicine gives another key.</param>
/// <param name="AllergenDescription">The active ingredient.</param>
/// <param name="MatchBasis"><c>ActiveIngredient</c>: exactly the same ingredient.</param>
/// <param name="Severity">Null, like <paramref name="Reaction"/>, when <paramref name="DetailRestricted"/>: the user may not read medical data.</param>
/// <param name="Acknowledgement">Null while the alert is open.</param>
public sealed record PrescriptionAlert(
    string Type, Guid ItemId, Guid MedicineId, string AlertKey, string AllergenDescription, string? AllergenDescriptionAr, string MatchBasis, string? Severity, string? Reaction, bool DetailRestricted,
    AlertAcknowledgement? Acknowledgement);

/// <param name="Reason">Free text about the patient, so null when the user may not read medical data.</param>
public sealed record AlertAcknowledgement(string? Reason, string By, DateTimeOffset At);

/// <param name="Status"><c>Checked</c>, <c>NoPatient</c>, or <c>Unavailable</c> when the allergies could not be compared.</param>
/// <param name="Mode">The setting <c>AllergyAlertMode</c>. With <c>Block</c> an acknowledged alert still stops the sale. Null without a check.</param>
/// <param name="UnmatchedFreeTextAllergyCount">Allergies written as text; somebody must read them.</param>
public sealed record PrescriptionAlerts(
    string Status, string? Mode, IReadOnlyList<PrescriptionAlert> Alerts, int UnmatchedFreeTextAllergyCount, IReadOnlyList<Guid> MedicinesWithoutIngredients)
{
    public const string Checked = "Checked";
    public const string NoPatient = "NoPatient";
    public const string Unavailable = "Unavailable";

    public string Disclaimer { get; } =
        "Decision support only. Information depends on recorded patient data and may be incomplete. The pharmacist remains responsible for the dispensing decision.";
}

/// <summary>An alert that somebody who verifies prescriptions acknowledged for an item.</summary>
/// <param name="AllergyChangedAt">The allergy as it was then. It counts only while the allergy was not changed since.</param>
public sealed record AcknowledgedAlert(Guid PrescriptionItemId, Guid MedicineId, Guid AllergyId, DateTimeOffset AllergyChangedAt, string Reason, Guid AcknowledgedBy, string AcknowledgedByName, DateTimeOffset AcknowledgedAt);

/// <summary>What was acknowledged on a prescription does not have to be acknowledged again in the sale that dispenses it.</summary>
public interface IAcknowledgedAlerts
{
    /// <summary>The acknowledgements of these items. Unknown items and those of other branches are missing from the result.</summary>
    Task<IReadOnlyList<AcknowledgedAlert>> FindAsync(Guid organizationId, Guid branchId, IReadOnlyCollection<Guid> itemIds, DbTransaction? transaction, CancellationToken cancellationToken);
}
