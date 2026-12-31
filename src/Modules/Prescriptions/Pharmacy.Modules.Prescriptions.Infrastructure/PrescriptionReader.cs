using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;
using Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Reads a complete prescription and logs that it was shown. Every answer with a prescription, also to a change, comes from here.</summary>
public sealed class PrescriptionReader(Db db, IMedicalAccessLog accessLog, IPatientDirectory patients, ICatalogQueries catalog, IMalwareScanner scanner, ISaleReturnNumbers returns)
{
    public Task<Result<PrescriptionView>> GetAsync(BranchAccess access, Guid id, CancellationToken ct)
        => db.TransactAsync(s => ReadAsync(s, access, id), ct);

    /// <summary>The status changes, oldest first. Their reasons are free text about a patient, so reading them is logged too.</summary>
    public async Task<Result<IReadOnlyList<StatusChange>>> GetHistoryAsync(BranchAccess access, Guid id, CancellationToken ct)
    {
        var prescription = await GetAsync(access, id, ct);
        return prescription.IsSuccess ? Result<IReadOnlyList<StatusChange>>.Success(prescription.Value!.History) : Result<IReadOnlyList<StatusChange>>.Failure(prescription.Error!);
    }

    /// <summary>Reads in the transaction of a change; when the access cannot be logged, the change must roll back with it.</summary>
    internal async Task<Result<PrescriptionView>> ReadAsync(DbSession s, BranchAccess access, Guid id)
    {
        var organizationId = access.Actor.OrganizationId;
        var prescription = await s.FirstAsync("SELECT *, xmin::text AS etag FROM prescriptions.prescriptions WHERE organization_id = @o AND branch_id = @b AND id = @id",
            MapHeader, ("o", organizationId), ("b", access.BranchId), ("id", id));
        if (prescription is null)
        {
            return Result<PrescriptionView>.Failure(PrescriptionErrors.NotFound);
        }

        if (await access.LogAsync(s, accessLog, prescription.PatientId) is { } error)
        {
            return Result<PrescriptionView>.Failure(error);
        }

        var patient = prescription.PatientId is { } patientId ? (await patients.FindAsync(organizationId, [patientId], s.Transaction, s.Ct)).GetValueOrDefault(patientId) : null;
        var items = await ItemsAsync(s, access, prescription);
        return Result<PrescriptionView>.Success(prescription with
        {
            PatientId = patient?.Id ?? prescription.PatientId, // after a merge the patient who remains
            PatientName = patient?.FullName,
            Items = [.. items.Where(i => !i.IsRemoved)],
            RemovedItems = [.. items.Where(i => i.IsRemoved)],
            Attachments = await AttachmentService.ListAsync(s, access, id, scanner),
            DispensingRecords = await DispensingRecordsAsync(s, access, id),
            History = await HistoryAsync(s, access, id),
        });
    }

    private async Task<List<DispensingRecordView>> DispensingRecordsAsync(DbSession s, BranchAccess access, Guid id)
    {
        var records = await s.QueryAsync("SELECT * FROM prescriptions.dispensing_records WHERE organization_id = @o AND prescription_id = @id ORDER BY seq",
            r => new DispensingRecordView(r.Get<Guid>("id"), r.Get<Guid>("prescription_item_id"), r.Get<Guid>("sale_id"), r.Get<string>("sale_number")!, r.Get<Guid>("sale_line_id"), r.Get<Guid>("medicine_id"), r.Get<Guid>("prescribed_medicine_id"), r.Get<Guid?>("substitution_id"),
                r.Get<Guid>("batch_id"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"), r.Get<int>("quantity_base_units"), r.Get<int>("rounding_excess_base_units"), r.Get<int>("fill_number"),
                r.Get<Guid>("pharmacist_user_id"), r.Get<string>("pharmacist_name")!, r.Get<DateTimeOffset>("dispensed_at"), r.Get<Guid?>("reverses_dispensing_record_id")), ("o", access.Actor.OrganizationId), ("id", id));
        if (records.Count == 0)
        {
            return records;
        }

        var returned = await returns.FindAsync(s.Transaction!, access.Actor.OrganizationId, [.. records.Select(r => r.SaleLineId).Distinct()], s.Ct);
        return [.. records.Select(r => r with { ReturnNumbers = returned.GetValueOrDefault(r.SaleLineId) ?? [] })];
    }

    private static Task<List<StatusChange>> HistoryAsync(DbSession s, BranchAccess access, Guid id)
        => s.QueryAsync("""
            SELECT from_status, to_status, changed_by, changed_by_name, changed_at, reason
            FROM prescriptions.prescription_status_history WHERE organization_id = @o AND prescription_id = @id ORDER BY seq
            """, r => new StatusChange(r.Get<string>("from_status"), r.Get<string>("to_status")!, r.Get<Guid?>("changed_by"), r.Get<string>("changed_by_name"),
                r.Get<DateTimeOffset>("changed_at"), r.Get<string>("reason")), ("o", access.Actor.OrganizationId), ("id", id));

    private async Task<List<ItemView>> ItemsAsync(DbSession s, BranchAccess access, PrescriptionView prescription)
    {
        var items = await s.QueryAsync("SELECT * FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @id ORDER BY line_no",
            MapItem, ("o", access.Actor.OrganizationId), ("id", prescription.Id));
        var substitutions = await s.QueryAsync("SELECT * FROM prescriptions.prescription_item_substitutions WHERE organization_id = @o AND prescription_id = @id ORDER BY id",
            r => (Item: r.Get<Guid>("prescription_item_id"), Value: new SubstitutionView(
                r.Get<Guid>("id"), r.Get<Guid>("prescribed_medicine_id"), r.Get<Guid>("substitute_medicine_id"), r.Get<int>("item_quantity_base_units"), r.Get<int>("substitute_quantity_base_units"), r.Get<int>("dispensed_quantity_base_units"),
                r.Get<int>("fill_number"), r.Get<string>("reason")!, r.Get<string>("reason_text"), r.Get<bool>("patient_consent_obtained"), r.Get<bool>("is_catalog_alternative"), r.Get<Guid>("approved_by"),
                r.Get<string>("approved_by_name")!, r.Get<DateTimeOffset>("approved_at"), r.Get<bool>("is_active"))), ("o", access.Actor.OrganizationId), ("id", prescription.Id));
        var balances = await ItemBalances.ReadAsync(s, access.Actor.OrganizationId, [.. substitutions.Select(u => u.Item).Distinct()]);
        var medicines = await catalog.GetMedicinesAsync(
            access.Actor.OrganizationId, access.BranchId, [.. items.Select(i => i.MedicineId).OfType<Guid>().Concat(substitutions.Select(u => u.Value.SubstituteMedicineId)).Distinct()], s.Transaction, s.Ct);
        return [.. items.Select(i =>
        {
            var medicine = i.MedicineId is { } id ? medicines[id] : null;
            return i with
            {
                MedicineNameEn = medicine?.TradeNameEn,
                MedicineNameAr = medicine?.TradeNameAr,
                StrengthText = medicine?.StrengthText,
                PrescriptionClass = medicine?.PrescriptionClass,
                ItemVerifiedBy = i.IsRemoved ? null : prescription.VerifiedBy,
                ItemVerifiedAt = i.IsRemoved ? null : prescription.VerifiedAt,
                AvailableQuantityBaseUnits = balances.GetValueOrDefault(i.Id)?.Free ?? i.RemainingQuantityBaseUnits,
                Substitutions = [.. substitutions.Where(u => u.Item == i.Id).Select(u => u.Value with
                {
                    MedicineNameEn = medicines[u.Value.SubstituteMedicineId].TradeNameEn,
                    MedicineNameAr = medicines[u.Value.SubstituteMedicineId].TradeNameAr,
                    StrengthText = medicines[u.Value.SubstituteMedicineId].StrengthText,
                    PrescriptionClass = medicines[u.Value.SubstituteMedicineId].PrescriptionClass,
                    ETag = prescription.ETag,
                })],
                ETag = prescription.ETag,
            };
        })];
    }

    private static PrescriptionView MapHeader(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<Guid>("branch_id"), r.Get<string>("number")!, r.Get<string>("status")!,
        r.Get<Guid?>("patient_id"), null, r.Get<Guid>("prescriber_id"), r.Get<string>("prescriber_name_snapshot")!, r.Get<string>("prescriber_license_snapshot"),
        r.Get<DateOnly>("prescription_date"), r.Get<int>("validity_days"), r.Get<DateOnly>("expires_on"), r.Get<string>("notes"), r.Get<int>("refills_allowed"), r.Get<int>("refills_used"),
        r.Get<Guid?>("verified_by"), r.Get<DateTimeOffset?>("verified_at"), r.Get<int?>("checklist_version"),
        r.Get<string>("cancel_reason"), r.Get<Guid?>("cancelled_by"), r.Get<DateTimeOffset?>("cancelled_at"), r.Get<Guid>("created_by"), r.Get<DateTimeOffset>("created_at"), r.ETag());

    private static ItemView MapItem(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<int>("line_no"), r.Get<Guid?>("medicine_id"), null, null, null, null,
        r.Get<string>("free_text_medicine_name"), r.Get<Guid?>("medicine_id") is not null, r.Get<Guid?>("resolved_by"), r.Get<DateTimeOffset?>("resolved_at"),
        r.Get<string>("dosage"), r.Get<string>("frequency"), r.Get<int?>("duration_days"), r.Get<string>("route"), r.Get<string>("instructions"),
        r.Get<int>("prescribed_quantity"), r.Get<string>("prescribed_unit")!, r.Get<int?>("prescribed_quantity_base_units"), r.Get<int>("dispensed_quantity_base_units"),
        r.Get<int?>("remaining_quantity_base_units"), r.Get<bool>("is_removed"));
}
