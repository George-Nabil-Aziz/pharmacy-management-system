using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Patients.Infrastructure;

/// <summary>The state of a patient that decides whether the record may be changed.</summary>
/// <param name="BirthYear">Null when it is not known.</param>
internal sealed record PatientRecord(string Status, string AllergyStatus, string FullName, int? BirthYear)
{
    public static readonly Error NotFound = new("PATIENTS.NOT_FOUND", "The patient was not found.", ErrorKind.NotFound);
    public static readonly Error StatusUnchanged = new("PATIENTS.STATUS_UNCHANGED", "The record already has this status.", ErrorKind.Conflict);
    private static readonly Error Inactive = new("PATIENTS.PATIENT_INACTIVE", "The patient is not active.", ErrorKind.Unprocessable);
    private static readonly Error Merged = new("PATIENTS.PATIENT_MERGED", "The patient was merged into another patient.", ErrorKind.Unprocessable);
    private static readonly Error Anonymized = new("PATIENTS.PATIENT_ANONYMIZED", "The patient was anonymized.", ErrorKind.Unprocessable);

    /// <summary>
    /// Locks the patient row until the end of the transaction, so that changes of one patient run one after the other,
    /// and checks that the patient may be changed (VR-07-023).
    /// </summary>
    public static Task<Result<PatientRecord>> LockForChangeAsync(DbSession s, Guid organizationId, Guid patientId, bool allowInactive = false)
        => LockAsync(s, organizationId, patientId, "FOR NO KEY UPDATE", allowInactive);

    /// <summary>
    /// Locks an active patient against changes, medical ones included, until the end of the transaction. Several sales can use
    /// the same patient at the same time.
    /// </summary>
    public static Task<Result<PatientRecord>> LockForUseAsync(DbSession s, Guid organizationId, Guid patientId) => LockAsync(s, organizationId, patientId, "FOR SHARE", allowInactive: false);

    /// <summary>
    /// The strongest lock: it also waits for a document that is being written with a link to the patient, and holds back every new one,
    /// so that no prescription can appear beside the check for active ones.
    /// </summary>
    public static Task<Result<PatientRecord>> LockForAnonymizationAsync(DbSession s, Guid organizationId, Guid patientId) => LockAsync(s, organizationId, patientId, "FOR UPDATE", allowInactive: true);

    /// <param name="mode">A constant.</param>
    private static async Task<Result<PatientRecord>> LockAsync(DbSession s, Guid organizationId, Guid patientId, string mode, bool allowInactive)
    {
        var patient = await s.FirstAsync("SELECT status, allergy_status, full_name, COALESCE(extract(year FROM date_of_birth)::integer, birth_year) FROM patients.patients WHERE organization_id = @o AND id = @id " + mode,
            r => new PatientRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3)), ("o", organizationId), ("id", patientId));
        var error = patient?.Status switch
        {
            null => NotFound,
            "Merged" => Merged,
            "Anonymized" => Anonymized,
            "Inactive" when !allowInactive => Inactive,
            _ => null,
        };
        return error is null ? Result<PatientRecord>.Success(patient!) : Result<PatientRecord>.Failure(error);
    }

    public static Task<bool> ExistsAsync(DbSession s, Guid organizationId, Guid patientId)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM patients.patients WHERE organization_id = @o AND id = @id)", ("o", organizationId), ("id", patientId));
}

internal static class Text
{
    /// <summary>Trimmed text; empty becomes null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
