using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Error catalog of the module (SPEC-08 §12). Errors of a single request field are field errors of a 400 instead.</summary>
internal static class PrescriptionErrors
{
    public static readonly Error NotFound = new("PRESCRIPTIONS.NOT_FOUND", "The record was not found.", ErrorKind.NotFound);
    public static readonly Error InvalidStatus = new("PRESCRIPTIONS.INVALID_STATUS_TRANSITION", "This is not possible in the current status.", ErrorKind.Conflict);
    public static readonly Error ImmutableAfterDispensing = new("PRESCRIPTIONS.IMMUTABLE_AFTER_DISPENSING", "The prescription cannot change after something was dispensed.", ErrorKind.Conflict);
    public static readonly Error DateInFuture = Unprocessable("DATE_IN_FUTURE", "The prescription date is in the future.");
    public static readonly Error AlreadyExpired = Unprocessable("ALREADY_EXPIRED", "The prescription is no longer valid.");
    public static readonly Error PrescriberInvalid = Unprocessable("PRESCRIBER_INVALID", "The prescriber was not found or is not active.");
    public static readonly Error PatientInvalid = Unprocessable("PATIENT_INVALID", "The patient was not found or is not active.");
    public static readonly Error MedicineInvalid = Unprocessable("MEDICINE_INVALID", "The medicine was not found or is not active.");
    public static readonly Error ItemLimitReached = Unprocessable("ITEM_LIMIT_REACHED", "A prescription can have at most 30 items.");
    public static readonly Error NoItems = Unprocessable("NO_ITEMS", "The prescription has no items.");
    public static readonly Error PatientRequired = Unprocessable("PATIENT_REQUIRED", "A medicine of this prescription needs a patient.");
    public static readonly Error Expired = Unprocessable("EXPIRED", "The prescription is no longer valid.");
    public static readonly Error ItemUnresolved = Unprocessable("ITEM_UNRESOLVED", "Choose a catalog medicine for every item first.");
    public static readonly Error AttachmentRequired = Unprocessable("ATTACHMENT_REQUIRED", "An image of the prescription is required.");
    public static readonly Error ChecklistIncomplete = Unprocessable("CHECKLIST_INCOMPLETE", "Confirm every checklist entry and every item.");

    public static readonly Error OverrideReasonRequired = Unprocessable("OVERRIDE_REASON_REQUIRED", "Give a reason of 10 to 500 characters.")
        with { FieldErrors = new Dictionary<string, string[]> { ["reason"] = ["PRESCRIPTIONS.OVERRIDE_REASON_REQUIRED"] } };

    /// <summary>422 with the open alerts, as <c>alerts</c>. It is medical data: the check that found them has logged the access.</summary>
    public static Error AlertOverrideRequired(IReadOnlyList<PrescriptionAlert> open)
        => Unprocessable("ALERT_OVERRIDE_REQUIRED", "An allergy alert must be acknowledged first.") with { Extensions = new Dictionary<string, object?> { ["alerts"] = open } };

    public static readonly Error SubstitutionDisabled = Unprocessable("SUBSTITUTION_DISABLED", "This pharmacy does not substitute medicines.");
    public static readonly Error SubstitutionInvalid = Field(Unprocessable("SUBSTITUTION_INVALID", "Choose another active medicine than the prescribed one."), "substituteMedicineId");
    public static readonly Error SubstitutionReasonRequired = Field(Unprocessable("SUBSTITUTION_REASON_REQUIRED", "Explain the reason in 5 to 500 characters."), "reasonText");
    public static readonly Error ConsentRequired = Field(Unprocessable("CONSENT_REQUIRED", "The patient must agree to the other medicine."), "patientConsentObtained");
    public static readonly Error NothingRemains = Unprocessable("QUANTITY_EXCEEDS_REMAINING", "Nothing remains of this item.");
    public static readonly Error RefillsDisabled = Unprocessable("REFILLS_DISABLED", "This pharmacy does not use refills.");
    public static readonly Error NoRefillsRemaining = Unprocessable("NO_REFILLS_REMAINING", "Every allowed refill was used.");
    public static readonly Error RefillControlled = Unprocessable("REFILL_CONTROLLED", "A prescription with a controlled medicine cannot be refilled.");
    public static readonly Error NotDispensable = Unprocessable("NOT_DISPENSABLE", "The prescription is not verified, or nothing of it can be dispensed.");
    public static readonly Error RegisterRangeTooLarge = Unprocessable("REGISTER_RANGE_TOO_LARGE", "Choose a period of at most 366 days.");

    /// <summary>The code of the Patients module, because it is the same refusal.</summary>
    public static readonly Error AccessLogUnavailable = new("PATIENTS.ACCESS_LOG_UNAVAILABLE", "Medical data cannot be shown because the access could not be recorded.", ErrorKind.Unavailable);

    private static Error Field(Error error, string field) => error with { FieldErrors = new Dictionary<string, string[]> { [field] = [error.Code] } };

    private static Error Unprocessable(string name, string message) => new("PRESCRIPTIONS." + name, message, ErrorKind.Unprocessable);
}
