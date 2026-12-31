using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Infrastructure.Consents;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>
/// The two ways to touch medical data. Both write the access log in their transaction, so nothing is answered or changed
/// without an entry (BR-07-004), and a change needs an active patient who agreed (FR-07-011).
/// </summary>
public sealed class MedicalRecords(Db db, MedicalAccessLog accessLog, ISettingsReader settings)
{
    private static readonly Error ConsentRequired = new("PATIENTS.CONSENT_REQUIRED", "The patient has not agreed to the storage of medical data.", ErrorKind.Unprocessable);

    /// <summary>Logs the access, then reads. The caller gets the data only after the log entry was committed.</summary>
    /// <param name="read">Gets the id of the patient to read, which after a merge is another one than <paramref name="patientId"/>.</param>
    internal Task<Result<T>> ReadAsync<T>(MedicalAccess access, Guid patientId, string[] categories, Func<DbSession, Guid, Task<T>> read, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            if (await PatientRecord.ResolveAsync(s, access.Actor.OrganizationId, patientId, hold: true) is not { } person)
            {
                return Result<T>.Failure(PatientRecord.NotFound);
            }

            return await accessLog.WriteAsync(s, access, person, categories) is { } notLogged ? Result<T>.Failure(notLogged) : Result<T>.Success(await read(s, person));
        }, ct);

    /// <summary>Runs a change while the patient is locked. Its answer contains medical data too, so it is logged.</summary>
    internal async Task<Result<T>> ChangeAsync<T>(MedicalAccess access, Guid patientId, string category, Func<DbSession, PatientRecord, Task<Result<T>>> change, CancellationToken ct)
    {
        var organizationId = access.Actor.OrganizationId;
        var consentNeeded = await settings.GetAsync(PharmacySettings.RequireConsentForMedicalData, organizationId, null, ct); // outside, to use one connection at a time
        return await db.TransactAsync(async s =>
        {
            var patient = await PatientRecord.LockForChangeAsync(s, organizationId, patientId);
            if (!patient.IsSuccess)
            {
                return Result<T>.Failure(patient.Error!);
            }

            if (consentNeeded && await ConsentService.EffectiveAsync(s, organizationId, patientId, ConsentService.MedicalDataStorage) != "Granted")
            {
                return Result<T>.Failure(ConsentRequired);
            }

            var changed = await change(s, patient.Value!);
            return changed.IsSuccess && await accessLog.WriteAsync(s, access, patientId, category) is { } notLogged ? Result<T>.Failure(notLogged) : changed;
        }, ct);
    }

    /// <summary>The audit names the changed fields but never holds medical values (FR-07-020).</summary>
    internal static Task AuditAsync(DbSession s, MedicalAccess access, Guid patientId, string entityType, Guid entityId, IEnumerable<string> changedFields)
        => s.AuditAsync(access.Actor, "PATIENTS.MEDICAL_DATA_CHANGED", entityType, entityId, after: new { patientId, changedFields }, branchId: access.BranchId);

    /// <summary>The reason of a status change, trimmed; null when it is too short or too long (VR-07-015).</summary>
    internal static string? Reason(string? text) => Text.Clean(text) is { Length: >= 5 and <= 500 } reason ? reason : null;
}
