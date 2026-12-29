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
        return (await s.QueryAsync("SELECT id, full_name, status FROM patients.patients WHERE organization_id = @o AND id = ANY(@ids)",
            r => new PatientInfo(r.GetGuid(0), r.GetString(1), r.GetString(2) == "Active"), ("o", organizationId), ("ids", patientIds.ToArray()))).ToDictionary(p => p.Id);
    }

    public async Task<bool> LockActiveAsync(DbTransaction transaction, Guid organizationId, Guid patientId, CancellationToken cancellationToken)
        => (await PatientRecord.LockForUseAsync(DbSession.Join(transaction, cancellationToken), organizationId, patientId)).IsSuccess;
}
