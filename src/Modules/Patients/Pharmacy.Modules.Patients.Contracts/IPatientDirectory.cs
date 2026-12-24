using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <param name="IsActive">Only an active patient can be used on a new document.</param>
public sealed record PatientInfo(Guid Id, string FullName, bool IsActive);

public interface IPatientDirectory
{
    /// <summary>The patients with these ids; unknown ids are missing from the result. Pass the transaction when the caller has one open.</summary>
    Task<IReadOnlyDictionary<Guid, PatientInfo>> FindAsync(
        Guid organizationId, IReadOnlyCollection<Guid> patientIds, DbTransaction? transaction, CancellationToken cancellationToken);
}
