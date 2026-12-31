using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

/// <summary>Reads what the POS may dispense (US-08-12-AC1).</summary>
public sealed class DispensablePrescriptions(Db db, IMedicalAccessLog accessLog, IPatientDirectory patients, AllergyAlerts alerts) : IDispensablePrescriptions
{
    public async Task<DispensableResult> GetAsync(DispensableQuery query, Guid prescriptionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var result = await db.TransactAsync(s => ReadAsync(s, query, prescriptionId), cancellationToken);
        if (result.Value is { } prescription)
        {
            var access = new SaleAccess(query.OrganizationId, query.BranchId, query.UserId, query.UserName, query.Endpoint, query.CorrelationId);
            var found = await alerts.ReadAsync(access, prescriptionId, query.WithMedicalDetail, cancellationToken);
            result = found.IsSuccess ? Result<DispensablePrescription>.Success(prescription with { Alerts = found.Value! }) : Result<DispensablePrescription>.Failure(found.Error!);
        }

        return new DispensableResult(result.Value, result.Error is { } e ? new PrescriptionFailure(e.Code, e.Message, e.Kind.ToString()) : null);
    }

    private async Task<Result<DispensablePrescription>> ReadAsync(DbSession s, DispensableQuery query, Guid id)
    {
        var found = await s.FirstAsync("""
            SELECT id, number, status, patient_id, prescriber_name_snapshot, expires_on FROM prescriptions.prescriptions WHERE organization_id = @o AND branch_id = @b AND id = @id
            """, r => new DispensablePrescription(r.GetGuid(0), r.GetString(1), r.GetString(2), r.Get<Guid?>("patient_id"), null, r.GetString(4), r.GetFieldValue<DateOnly>(5), []) { Alerts = new PrescriptionAlerts(PrescriptionAlerts.Unavailable, null, [], 0, []) },
            ("o", query.OrganizationId), ("b", query.BranchId), ("id", id));
        var error = found is null ? PrescriptionErrors.NotFound
            : found.Status == PrescriptionStatus.Expired ? PrescriptionErrors.Expired
            : found.Status is not (PrescriptionStatus.Verified or PrescriptionStatus.PartiallyDispensed) ? PrescriptionErrors.NotDispensable
            : Validity.IsExpired(found.ExpiresOn, query.BusinessDate) ? PrescriptionErrors.Expired
            : null;
        if (error is not null)
        {
            return Result<DispensablePrescription>.Failure(error);
        }

        PatientInfo? patient = null; // after a merge the one who remains, because only they can be the patient of the sale
        if (found!.PatientId is { } patientId)
        {
            if (!await accessLog.TryRecordAsync(s.Transaction!, new MedicalDataAccess(query.OrganizationId, query.BranchId, patientId, query.UserId, query.UserName, query.Endpoint, query.CorrelationId), s.Ct))
            {
                return Result<DispensablePrescription>.Failure(PrescriptionErrors.AccessLogUnavailable);
            }

            patient = (await patients.FindAsync(query.OrganizationId, [patientId], s.Transaction, s.Ct)).GetValueOrDefault(patientId);
        }

        var ids = await s.QueryAsync("SELECT id FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @id AND NOT is_removed", r => r.GetGuid(0), ("o", query.OrganizationId), ("id", id));
        var balances = await ItemBalances.ReadAsync(s, query.OrganizationId, ids);
        var items = await s.QueryAsync("SELECT * FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @id AND NOT is_removed ORDER BY line_no",
            r => (Item: new DispensableItem(r.Get<Guid>("id"), r.Get<int>("line_no"), r.Get<Guid>("medicine_id"), r.Get<string>("dosage"), r.Get<string>("frequency"), r.Get<string>("instructions"),
                r.Get<int>("prescribed_quantity_base_units"), r.Get<int>("dispensed_quantity_base_units"), r.Get<int>("remaining_quantity_base_units"), 0, null), Balance: balances[r.Get<Guid>("id")]), ("o", query.OrganizationId), ("id", id));
        return Result<DispensablePrescription>.Success(found with { PatientId = patient?.Id ?? found.PatientId, PatientName = patient?.FullName, Items = [.. items.Select(i => i.Item with
        {
            AvailableQuantityBaseUnits = i.Balance.Free,
            Substitute = i.Balance.Active is { } active && i.Balance.SubstituteUnits > 0 ? new DispensableSubstitute(active.Id, active.MedicineId, i.Balance.SubstituteUnits) : null,
        })] });
    }
}
