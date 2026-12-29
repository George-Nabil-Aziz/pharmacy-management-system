using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <summary>A prescription that is still in use, and the register of controlled medicines, need to know who the patient is (FR-07-040, REG-02).</summary>
public sealed class PatientPrescriptionGuard : IPatientDocuments
{
    public async Task<IReadOnlyList<string>> FindBlockingReasonsAsync(DbTransaction transaction, Guid organizationId, Guid patientId, CancellationToken cancellationToken)
        => await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT 'ActivePrescription' WHERE EXISTS (SELECT 1 FROM prescriptions.prescriptions WHERE organization_id = @o AND patient_id = @p AND status IN ('PendingVerification', 'Verified', 'PartiallyDispensed'))
            UNION ALL SELECT 'ControlledRegisterEntry' WHERE EXISTS (SELECT 1 FROM prescriptions.controlled_medicine_register_entries WHERE organization_id = @o AND patient_id = @p)
            """, r => r.GetString(0), ("o", organizationId), ("p", patientId));

    /// <summary>The reasons of acknowledged allergy alerts are free text about the patient (US-07-17).</summary>
    public Task AnonymizeAsync(DbTransaction transaction, Guid organizationId, Guid patientId, string replacementName, CancellationToken cancellationToken)
        => DbSession.Join(transaction, cancellationToken).ExecuteAsync("UPDATE prescriptions.prescription_alert_overrides SET reason = '' WHERE organization_id = @o AND patient_id = @p AND reason <> ''", ("o", organizationId), ("p", patientId));
}
