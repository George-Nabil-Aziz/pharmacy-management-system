using System.Runtime.CompilerServices;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>What was sold to a patient, for the copy of their data (US-07-16).</summary>
public sealed class PatientExportSales(Db db) : IPatientExportSection
{
    private sealed record Entry(
        DateOnly Date, string SaleNumber, string SaleStatus, string MedicineNameEn, string? MedicineNameAr, int QuantityBaseUnits, int ReturnedQuantityBaseUnits, string BaseUnitNameEn, string? BaseUnitNameAr,
        string? PrescriptionNumber);

    public string Name => "medicationHistory";

    public async IAsyncEnumerable<object> ReadAsync(Guid organizationId, IReadOnlyCollection<Guid> patientIds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        await foreach (var entry in s.StreamAsync($"""
            SELECT s.business_date, s.invoice_number, s.status, l.medicine_name_en, l.medicine_name_ar, l.quantity_base_units, {PatientHistory.ReturnedQuantity} AS returned, l.base_unit_name_en, l.base_unit_name_ar, l.prescription_number
            FROM sales.sales s JOIN sales.sale_lines l ON l.organization_id = s.organization_id AND l.sale_id = s.id
            WHERE s.organization_id = @o AND s.patient_id = ANY(@p) ORDER BY s.completed_at, s.id, l.line_number
            """, r => new Entry(r.Get<DateOnly>("business_date"), r.Get<string>("invoice_number")!, r.Get<string>("status")!, r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"), r.Get<int>("quantity_base_units"),
                r.Get<int>("returned"), r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"), r.Get<string>("prescription_number")), ("o", organizationId), ("p", patientIds.ToArray())))
        {
            yield return entry;
        }
    }
}
