using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <summary>A prescription that is still in use, and the register of controlled medicines, need to know who the patient is (FR-07-040, REG-02).</summary>
public sealed class PatientPrescriptionGuard : IPatientDocuments
{
    public async Task<IReadOnlyList<string>> FindBlockingReasonsAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> patientIds, CancellationToken cancellationToken)
        => await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT 'ActivePrescription' WHERE EXISTS (SELECT 1 FROM prescriptions.prescriptions WHERE organization_id = @o AND patient_id = ANY(@p) AND status IN ('PendingVerification', 'Verified', 'PartiallyDispensed'))
            UNION ALL SELECT 'ControlledRegisterEntry' WHERE EXISTS (SELECT 1 FROM prescriptions.controlled_medicine_register_entries WHERE organization_id = @o AND patient_id = ANY(@p))
            """, r => r.GetString(0), ("o", organizationId), ("p", patientIds.ToArray()));

    /// <summary>The reasons of acknowledged allergy alerts and of substitutions are free text about the patient (US-07-17).</summary>
    public Task AnonymizeAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> patientIds, string replacementName, CancellationToken cancellationToken)
        => DbSession.Join(transaction, cancellationToken).ExecuteAsync("""
            UPDATE prescriptions.prescription_alert_overrides SET reason = '' WHERE organization_id = @o AND patient_id = ANY(@p) AND reason <> '';
            UPDATE prescriptions.prescription_item_substitutions u SET reason_text = '' FROM prescriptions.prescriptions p
                WHERE u.organization_id = @o AND u.reason_text IS NOT NULL AND p.organization_id = @o AND p.id = u.prescription_id AND p.patient_id = ANY(@p);
            """, ("o", organizationId), ("p", patientIds.ToArray()));
}
