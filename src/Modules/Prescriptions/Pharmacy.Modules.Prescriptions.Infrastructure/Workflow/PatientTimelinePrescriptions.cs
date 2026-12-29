using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <summary>Registered prescriptions and their dispensing in the timeline of a patient (US-07-12), for whoever may see prescriptions.</summary>
public sealed class PatientTimelinePrescriptions : IPatientTimelineSource
{
    public string Permission => "prescriptions.prescriptions.read";

    public IReadOnlyCollection<string> Types { get; } = [TimelineTypes.PrescriptionRegistered, TimelineTypes.Dispensing];

    /// <summary>A sale has one dispensing record for each batch; together they are one event for each prescription, with the id of the first.</summary>
    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(DbTransaction transaction, TimelineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT id, type, at, patient_id, branch_id, user_id, user_name, number, status, prescription_id FROM (
                SELECT p.id, 'PrescriptionRegistered' AS type, p.created_at AS at, p.patient_id, p.branch_id, p.created_by AS user_id, NULL AS user_name, p.number, p.status, p.id AS prescription_id
                FROM prescriptions.prescriptions p
                WHERE 'PrescriptionRegistered' = ANY(@types) AND p.organization_id = @o AND p.patient_id = ANY(@p) AND (@branches::uuid[] IS NULL OR p.branch_id = ANY(@branches))
                UNION ALL
                SELECT (array_agg(d.id ORDER BY d.seq))[1], 'Dispensing', d.dispensed_at, p.patient_id, d.branch_id, d.pharmacist_user_id, d.pharmacist_name, p.number,
                    CASE WHEN bool_or(EXISTS (SELECT 1 FROM prescriptions.dispensing_records r WHERE r.organization_id = d.organization_id AND r.reverses_dispensing_record_id = d.id)) THEN 'Reversed' END, p.id
                FROM prescriptions.prescriptions p JOIN prescriptions.dispensing_records d ON d.organization_id = p.organization_id AND d.prescription_id = p.id AND d.reverses_dispensing_record_id IS NULL
                WHERE 'Dispensing' = ANY(@types) AND p.organization_id = @o AND p.patient_id = ANY(@p) AND (@branches::uuid[] IS NULL OR d.branch_id = ANY(@branches))
                GROUP BY p.id, d.sale_id, d.dispensed_at, d.branch_id, d.pharmacist_user_id, d.pharmacist_name) e
            WHERE @at::timestamptz IS NULL OR (at, id) < (@at, @before)
            ORDER BY at DESC, id DESC LIMIT @limit
            """, r => new TimelineEvent(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetGuid(3), r.GetGuid(4), r.GetGuid(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), r.GetGuid(9)),
            ("types", request.Types.ToArray()), ("o", request.OrganizationId), ("p", request.PatientIds.ToArray()), ("branches", request.BranchIds?.ToArray()), ("at", request.Before), ("before", request.BeforeId), ("limit", request.Limit));
    }
}
