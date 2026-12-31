using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>
/// A module that keeps documents about patients registers this, because the Patients module may not call it. Both methods run in the
/// transaction of the anonymization, while the patient is locked. They get all records of the person: the patient and everybody merged into them.
/// </summary>
public interface IPatientDocuments
{
    /// <summary>Why the patient cannot be anonymized now (FR-07-040), for example <c>ActivePrescription</c>. Empty when nothing is in the way.</summary>
    Task<IReadOnlyList<string>> FindBlockingReasonsAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> patientIds, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Replaces copies of the name. The documents themselves stay.</summary>
    Task AnonymizeAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> patientIds, string replacementName, CancellationToken cancellationToken) => Task.CompletedTask;
}
