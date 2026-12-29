using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

public sealed class PrescribedDoses(Db db, IMedicalAccessLog accessLog, ICatalogQueries catalog) : IPrescribedDoses
{
    private sealed record Row(Guid Id, string Number, Guid? PatientId, Guid MedicineId, string? Dosage, string? Frequency, string? Route, string? Instructions);

    public async Task<PrescribedDosesResult> FindAsync(DispensableQuery query, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var result = await db.TransactAsync(async s =>
        {
            var rows = await s.QueryAsync("""
                SELECT i.id, p.number, p.patient_id, i.medicine_id, i.dosage, i.frequency, i.route, i.instructions
                FROM prescriptions.prescription_items i JOIN prescriptions.prescriptions p ON p.organization_id = i.organization_id AND p.id = i.prescription_id
                WHERE i.organization_id = @o AND i.branch_id = @b AND i.id = ANY(@ids) AND i.medicine_id IS NOT NULL
                """, r => new Row(r.GetGuid(0), r.GetString(1), r.Get<Guid?>("patient_id"), r.GetGuid(3), r.Get<string>("dosage"), r.Get<string>("frequency"), r.Get<string>("route"), r.Get<string>("instructions")),
                ("o", query.OrganizationId), ("b", query.BranchId), ("ids", itemIds.ToArray()));
            foreach (var patientId in rows.Select(r => r.PatientId).OfType<Guid>().Distinct())
            {
                if (!await accessLog.TryRecordAsync(s.Transaction!, new MedicalDataAccess(query.OrganizationId, query.BranchId, patientId, query.UserId, query.UserName, query.Endpoint, query.CorrelationId), s.Ct))
                {
                    return Result<IReadOnlyDictionary<Guid, PrescribedDose>>.Failure(PrescriptionErrors.AccessLogUnavailable);
                }
            }

            var medicines = await catalog.GetMedicinesAsync(query.OrganizationId, query.BranchId, [.. rows.Select(r => r.MedicineId).Distinct()], s.Transaction, s.Ct);
            return Result<IReadOnlyDictionary<Guid, PrescribedDose>>.Success(rows.ToDictionary(r => r.Id, r => new PrescribedDose(
                r.Id, r.Number, r.PatientId, r.MedicineId, medicines[r.MedicineId].TradeNameEn, medicines[r.MedicineId].TradeNameAr, medicines[r.MedicineId].StrengthText, r.Dosage, r.Frequency, r.Route, r.Instructions)));
        }, cancellationToken);
        return new PrescribedDosesResult(result.Value ?? new Dictionary<Guid, PrescribedDose>(), result.Error is { } e ? new PrescriptionFailure(e.Code, e.Message, e.Kind.ToString()) : null);
    }
}
