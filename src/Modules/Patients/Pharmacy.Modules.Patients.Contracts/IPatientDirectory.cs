using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <param name="IsActive">Only an active patient can be used on a new document.</param>
public sealed record PatientInfo(Guid Id, string FullName, bool IsActive);

public interface IPatientDirectory
{
    /// <summary>The patients with these ids; unknown ids are missing from the result. Pass the transaction when the caller has one open.</summary>
    Task<IReadOnlyDictionary<Guid, PatientInfo>> FindAsync(
        Guid organizationId, IReadOnlyCollection<Guid> patientIds, DbTransaction? transaction, CancellationToken cancellationToken);

    /// <summary>For a new link to a patient: true when the patient is active, and it stays so until the transaction ends.</summary>
    Task<bool> LockActiveAsync(DbTransaction transaction, Guid organizationId, Guid patientId, CancellationToken cancellationToken);
}
