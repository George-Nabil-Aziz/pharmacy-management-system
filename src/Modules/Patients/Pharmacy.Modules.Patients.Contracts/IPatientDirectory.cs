using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>A patient by the id that a document has.</summary>
/// <param name="Id">Another id than the one asked for when that record was merged: always the patient who remains (US-07-15).</param>
/// <param name="IsActive">Only an active patient can be used on a new document.</param>
public sealed record PatientInfo(Guid Id, string FullName, bool IsActive);

public interface IPatientDirectory
{
    /// <summary>The patients by the ids asked for; unknown ids are missing from the result. Pass the transaction when the caller has one open.</summary>
    Task<IReadOnlyDictionary<Guid, PatientInfo>> FindAsync(
        Guid organizationId, IReadOnlyCollection<Guid> patientIds, DbTransaction? transaction, CancellationToken cancellationToken);

    /// <summary>
    /// The ids under which documents of this person are stored: first the patient who remains, then every record merged into them. A merge
    /// never changes a sale or a prescription, so a list of the documents of one patient needs all of these. It is the same for each of
    /// them, and empty when the patient does not exist. Write the access log for the first one.
    /// </summary>
    Task<IReadOnlyList<Guid>> RecordsOfAsync(Guid organizationId, Guid patientId, DbTransaction? transaction, CancellationToken cancellationToken);

    /// <summary>For a new link to a patient: true when the patient is active, and it stays so until the transaction ends.</summary>
    Task<bool> LockActiveAsync(DbTransaction transaction, Guid organizationId, Guid patientId, CancellationToken cancellationToken);
}
