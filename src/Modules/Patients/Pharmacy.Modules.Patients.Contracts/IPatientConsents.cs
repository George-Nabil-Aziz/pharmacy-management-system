namespace Pharmacy.Modules.Patients.Contracts;

public interface IPatientConsents
{
    /// <summary>
    /// The effective consent to receive notifications: <c>Granted</c>, <c>Withdrawn</c>, or null when none was recorded.
    /// Send a message to the patient only when it is <c>Granted</c> (FR-07-012).
    /// </summary>
    Task<string?> GetNotificationConsentAsync(Guid organizationId, Guid patientId, CancellationToken cancellationToken);
}
