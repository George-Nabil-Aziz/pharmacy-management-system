namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>
/// A part of the copy of a patient's data (US-07-16) that another module holds. The Patients module writes the file and logs it; it may
/// not call the other modules, so they register their part.
/// </summary>
public interface IPatientExportSection
{
    /// <summary>The property of the file, for example <c>medicationHistory</c>.</summary>
    string Name { get; }

    /// <summary>
    /// The entries, oldest first; each becomes an object with the property names of its type in camel case. Nothing about other patients,
    /// no names or addresses of users, no images.
    /// </summary>
    /// <param name="patientIds">All records of the person: the patient and everybody merged into them.</param>
    IAsyncEnumerable<object> ReadAsync(Guid organizationId, IReadOnlyCollection<Guid> patientIds, CancellationToken cancellationToken);
}
