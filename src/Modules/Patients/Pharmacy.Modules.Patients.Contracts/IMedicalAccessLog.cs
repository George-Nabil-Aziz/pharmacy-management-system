using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>One answer that contains the prescription of a patient.</summary>
/// <param name="Endpoint">Method and route pattern.</param>
public sealed record PrescriptionAccess(Guid OrganizationId, Guid BranchId, Guid PatientId, Guid UserId, string UserName, string Endpoint, string TraceId);

/// <summary>The log of who saw medical data of a patient (US-07-05, BR-G-29).</summary>
public interface IMedicalAccessLog
{
    /// <summary>
    /// Records the access in the caller's transaction. When it returns false, answer 503 without medical data; the
    /// transaction can no longer be used. Answer with the data only after the transaction was committed.
    /// </summary>
    Task<bool> TryRecordAsync(DbTransaction transaction, PrescriptionAccess access, CancellationToken cancellationToken);
}
