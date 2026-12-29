using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

public sealed class PatientDirectory(Db db) : IPatientDirectory
{
    public async Task<IReadOnlyDictionary<Guid, PatientInfo>> FindAsync(
        Guid organizationId, IReadOnlyCollection<Guid> patientIds, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var s = transaction is null ? await db.OpenAsync(cancellationToken) : DbSession.Join(transaction, cancellationToken);
        return (await s.QueryAsync("""
            SELECT p.id, person.id, person.full_name, person.status FROM patients.patients p
            JOIN patients.patients person ON person.organization_id = p.organization_id AND person.id = COALESCE(p.merged_into_patient_id, p.id)
            WHERE p.organization_id = @o AND p.id = ANY(@ids)
            """, r => (Asked: r.GetGuid(0), Patient: new PatientInfo(r.GetGuid(1), r.GetString(2), r.GetString(3) == "Active")), ("o", organizationId), ("ids", patientIds.ToArray()))).ToDictionary(p => p.Asked, p => p.Patient);
    }

    public async Task<IReadOnlyList<Guid>> RecordsOfAsync(Guid organizationId, Guid patientId, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var s = transaction is null ? await db.OpenAsync(cancellationToken) : DbSession.Join(transaction, cancellationToken);
        return await PatientRecord.RecordsOfAsync(s, organizationId, patientId);
    }

    public async Task<bool> LockActiveAsync(DbTransaction transaction, Guid organizationId, Guid patientId, CancellationToken cancellationToken)
        => (await PatientRecord.LockForUseAsync(DbSession.Join(transaction, cancellationToken), organizationId, patientId)).IsSuccess;
}
