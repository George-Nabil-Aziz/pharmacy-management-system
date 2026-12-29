using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Patients.Infrastructure;

/// <summary>The state of a patient that decides whether the record may be changed.</summary>
/// <param name="BirthYear">Null when it is not known.</param>
internal sealed record PatientRecord(string Status, string AllergyStatus, string FullName, int? BirthYear)
{
    /// <summary>The patient who remains after a merge; never one who was merged too.</summary>
    private Guid? MergedInto { get; init; }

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
    /// so that no prescription can appear beside the check for active ones. While it is held, nobody can be merged into the patient.
    /// </summary>
    public static Task<Result<PatientRecord>> LockForAnonymizationAsync(DbSession s, Guid organizationId, Guid patientId) => LockAsync(s, organizationId, patientId, "FOR UPDATE", allowInactive: true);

    /// <param name="mode">A constant.</param>
    private static async Task<Result<PatientRecord>> LockAsync(DbSession s, Guid organizationId, Guid patientId, string mode, bool allowInactive)
    {
        var patient = await s.FirstAsync("SELECT status, allergy_status, full_name, COALESCE(extract(year FROM date_of_birth)::integer, birth_year), merged_into_patient_id FROM patients.patients WHERE organization_id = @o AND id = @id " + mode,
            r => new PatientRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3)) { MergedInto = r.Get<Guid?>("merged_into_patient_id") }, ("o", organizationId), ("id", patientId));
        var error = patient?.Status switch
        {
            null => NotFound,
            "Merged" => Merged with { Extensions = new Dictionary<string, object?> { ["survivingPatientId"] = patient.MergedInto } },
            "Anonymized" => Anonymized,
            "Inactive" when !allowInactive => Inactive,
            _ => null,
        };
        return error is null ? Result<PatientRecord>.Success(patient!) : Result<PatientRecord>.Failure(error);
    }

    /// <summary>
    /// The patient to read: after a merge the one who remains, so that an old link never shows half a person (FR-07-037). Null when the
    /// patient does not exist.
    /// </summary>
    /// <param name="hold">Keeps every merge of the patient waiting until the transaction ends. Without it the records could move away between this and reading them, and somebody with allergies would look like somebody without.</param>
    public static Task<Guid?> ResolveAsync(DbSession s, Guid organizationId, Guid patientId, bool hold = false)
        => s.ScalarAsync<Guid?>("SELECT COALESCE(merged_into_patient_id, id) FROM patients.patients WHERE organization_id = @o AND id = @id" + (hold ? " FOR KEY SHARE" : ""), ("o", organizationId), ("id", patientId));

    /// <summary>
    /// The ids of all records of one person: first the patient who remains, then everybody merged into them. Sales, prescriptions and the
    /// access log keep the id they were written with. Empty when the patient does not exist.
    /// </summary>
    public static async Task<Guid[]> RecordsOfAsync(DbSession s, Guid organizationId, Guid patientId, bool hold = false)
        => await ResolveAsync(s, organizationId, patientId, hold) is not { } person ? []
            : [.. await s.QueryAsync("SELECT id FROM patients.patients WHERE organization_id = @o AND (id = @id OR merged_into_patient_id = @id) ORDER BY id <> @id, id", r => r.GetGuid(0), ("o", organizationId), ("id", person))];
}

internal static class Text
{
    /// <summary>Trimmed text; empty becomes null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
