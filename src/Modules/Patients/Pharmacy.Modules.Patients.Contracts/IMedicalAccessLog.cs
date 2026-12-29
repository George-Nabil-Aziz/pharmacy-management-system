using System.Data.Common;

namespace Pharmacy.Modules.Patients.Contracts;

/// <summary>Kinds of medical data that other modules show.</summary>
public static class MedicalDataCategory
{
    public const string Prescriptions = "Prescriptions";
    public const string MedicationHistory = "MedicationHistory";
}

/// <summary>One answer with medical data of a patient that another module holds.</summary>
/// <param name="BranchId">Where the user works; null for a user of the whole organization who named no branch.</param>
/// <param name="Endpoint">Method and route pattern.</param>
public sealed record MedicalDataAccess(Guid OrganizationId, Guid? BranchId, Guid PatientId, Guid UserId, string UserName, string Endpoint, string TraceId, string Category = MedicalDataCategory.Prescriptions);

/// <summary>The log of who saw medical data of a patient (US-07-05, BR-G-29).</summary>
public interface IMedicalAccessLog
{
    /// <summary>
    /// Records the access in the caller's transaction. When it returns false, answer 503 without medical data; the
    /// transaction can no longer be used. Answer with the data only after the transaction was committed.
    /// </summary>
    Task<bool> TryRecordAsync(DbTransaction transaction, MedicalDataAccess access, CancellationToken cancellationToken);
}
