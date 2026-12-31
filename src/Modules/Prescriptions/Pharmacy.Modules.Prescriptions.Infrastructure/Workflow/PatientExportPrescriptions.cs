using System.Runtime.CompilerServices;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <summary>The prescriptions of a patient without their images, for the copy of their data (US-07-16).</summary>
public sealed class PatientExportPrescriptions(Db db) : IPatientExportSection
{
    private sealed record Entry(string Number, DateOnly PrescriptionDate, string PrescriberName, string Status, long ItemCount, long RemainingItemCount);

    public string Name => "prescriptionLinks";

    public async IAsyncEnumerable<object> ReadAsync(Guid organizationId, IReadOnlyCollection<Guid> patientIds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        await foreach (var entry in s.StreamAsync("""
            SELECT p.number, p.prescription_date, p.prescriber_name_snapshot, p.status,
                (SELECT count(*) FROM prescriptions.prescription_items i WHERE i.organization_id = p.organization_id AND i.prescription_id = p.id AND NOT i.is_removed),
                (SELECT count(*) FROM prescriptions.prescription_items i WHERE i.organization_id = p.organization_id AND i.prescription_id = p.id AND NOT i.is_removed AND i.remaining_quantity_base_units IS DISTINCT FROM 0)
            FROM prescriptions.prescriptions p WHERE p.organization_id = @o AND p.patient_id = ANY(@p) ORDER BY p.prescription_date, p.id
            """, r => new Entry(r.GetString(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5)), ("o", organizationId), ("p", patientIds.ToArray())))
        {
            yield return entry;
        }
    }
}
