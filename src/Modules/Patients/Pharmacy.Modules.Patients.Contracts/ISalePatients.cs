using System.Data.Common;
using System.Text.Json.Serialization;

namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>Who sells, in which branch and through which endpoint, for the access log.</summary>
/// <param name="Endpoint">Method and route pattern.</param>
public sealed record SaleAccess(Guid OrganizationId, Guid BranchId, Guid UserId, string UserName, string Endpoint, string TraceId);

/// <summary>Why somebody with <c>patients.allergy-alerts.acknowledge</c> accepts to hand out a medicine in spite of an allergy (BR-07-010).</summary>
/// <param name="ReasonText">Required for the reason <c>Other</c>.</param>
/// <param name="AllergyChangedAt">
/// For an acknowledgement that was given earlier, on a prescription (US-08-17): the allergy as it was then. It counts only while the
/// allergy was not changed since. Null for one that is given with the sale; a request cannot set it.
/// </param>
public sealed record AllergyAcknowledgement(Guid MedicineId, Guid AllergyId, string? ReasonCode, string? ReasonText, [property: JsonIgnore] DateTimeOffset? AllergyChangedAt = null);

/// <summary>A medicine with an ingredient that the patient is allergic to.</summary>
/// <param name="Severity">Null, like <paramref name="Reaction"/>, when <paramref name="DetailRestricted"/>: the user may not read medical data.</param>
/// <param name="ChangedAt">When the allergy was last changed, in any of its fields. Not part of an answer.</param>
public sealed record AllergyMatch(
    Guid MedicineId, Guid AllergyId, Guid ActiveIngredientId, string IngredientNameEn, string? IngredientNameAr, string? Severity, string? Reaction, bool DetailRestricted,
    [property: JsonIgnore] DateTimeOffset ChangedAt);

/// <summary>Allergies of a patient that concern some medicines. Decision support only (BR-07-009).</summary>
/// <param name="Mode">The setting <c>AllergyAlertMode</c>: <c>Warn</c> or <c>Block</c>.</param>
/// <param name="UnmatchedFreeTextAllergyCount">Allergies written as text. Nothing compares them with the medicines, so somebody must read them.</param>
/// <param name="MedicinesWithoutIngredients">Their composition is unknown, so the check says nothing about them.</param>
public sealed record AllergyCheck(
    Guid PatientId, string Mode, IReadOnlyList<AllergyMatch> Matches, int UnmatchedFreeTextAllergyCount, string AllergyStatus, IReadOnlyList<Guid> MedicinesWithoutIngredients)
{
    public const string Disclaimer = "Decision support only. Exact ingredient match; no cross-reactivity checked.";
}

public sealed record AllergyCheckResult(AllergyCheck? Check, PatientFailure? Failure);

/// <summary>The patient of a sale that may be completed.</summary>
/// <param name="Acknowledged">The matches with their acknowledgements. When there is one, somebody with the permission must have given it.</param>
public sealed record SalePatient(Guid Id, string FullName, IReadOnlyList<AcknowledgedMatch> Acknowledged);

public sealed record SalePatientResult(SalePatient? Patient, PatientFailure? Failure);

public sealed record AcknowledgedMatch(Guid MedicineId, Guid AllergyId, Guid ActiveIngredientId, string ReasonCode, string? ReasonText, DateTimeOffset? AllergyChangedAt = null);

/// <summary>An acknowledged match on a line of the sale.</summary>
public sealed record AcknowledgedLine(AcknowledgedMatch Match, Guid SaleLineId, Guid? PrescriptionItemId);

/// <summary>Why a patient cannot be used. Answer with it and roll back.</summary>
/// <param name="Kind">The name of an <c>ErrorKind</c>.</param>
public sealed record PatientFailure(
    string Code, string Message, string Kind, IReadOnlyDictionary<string, string[]>? FieldErrors = null, IReadOnlyDictionary<string, object?>? Extensions = null);

/// <summary>What selling needs to know about the linked patient (US-07-06, US-07-07).</summary>
public interface ISalePatients
{
    /// <summary>
    /// The allergies that concern these medicines, to be shown before the sale. Logged in its own transaction before anything is returned. For
    /// a merged record it answers with the patient who remains; the sale itself accepts only that one.
    /// </summary>
    /// <param name="withDetail">The user holds <c>patients.medical.read</c>.</param>
    Task<AllergyCheckResult> CheckAsync(SaleAccess access, Guid patientId, IReadOnlyCollection<Guid> medicineIds, bool withDetail, CancellationToken cancellationToken);

    /// <summary>
    /// Checks patient and allergies again inside the sale, whatever the POS showed before. The patient stays locked until the
    /// transaction ends, so neither the status nor an allergy can change before the sale is stored. Writes the access log in the
    /// same transaction. A refusal because of allergies names them in the extension <c>matches</c>, which is medical data:
    /// call <see cref="TryLogRefusalAsync"/> before answering with it.
    /// </summary>
    /// <param name="mode">The setting <c>AllergyAlertMode</c>, read before the transaction.</param>
    Task<SalePatientResult> CheckForSaleAsync(
        DbTransaction transaction, SaleAccess access, Guid patientId, IReadOnlyCollection<Guid> medicineIds, IReadOnlyList<AllergyAcknowledgement?> acknowledgements, string mode, CancellationToken cancellationToken);

    /// <summary>
    /// Records that a refused sale shows the allergy matches; the entry of the sale itself was rolled back with it. When it
    /// returns a failure, answer with that one and without the matches.
    /// </summary>
    Task<PatientFailure?> TryLogRefusalAsync(SaleAccess access, Guid patientId, CancellationToken cancellationToken);

    /// <summary>Stores the acknowledgements in the transaction of the sale.</summary>
    /// <param name="acknowledgedBy">The user who proved with a session or an override that they may acknowledge (BR-07-011).</param>
    Task AcknowledgeAsync(
        DbTransaction transaction, SaleAccess access, Guid saleId, Guid patientId, Guid acknowledgedBy, DateTimeOffset at, IReadOnlyList<AcknowledgedLine> lines, CancellationToken cancellationToken);
}
