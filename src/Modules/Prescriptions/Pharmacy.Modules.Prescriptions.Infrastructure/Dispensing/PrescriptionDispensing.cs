using System.Data.Common;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

/// <summary>Dispensing as a part of a sale (US-08-12, US-08-14).</summary>
public sealed class PrescriptionDispensing(ControlledRegister register) : IPrescriptionDispensing
{
    private sealed record LockedPrescription(Guid Id, Guid BranchId, string Number, string Status, Guid? PatientId, DateOnly ExpiresOn, int FillNumber);

    private sealed record LockedItem(Guid Id, Guid PrescriptionId, Guid? MedicineId, int Remaining, bool IsRemoved);

    public async Task<DispensingCheck> LockAsync(DbTransaction transaction, DispensingContext context, Guid? patientId, IReadOnlyList<LinkedLine> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        var s = DbSession.Join(transaction, cancellationToken);
        var itemIds = lines.Select(l => l.PrescriptionItemId).Distinct().ToArray();
        var (prescriptions, items) = await LockRowsAsync(s, context.OrganizationId, itemIds);

        // The chosen patient, or else the first one that a prescription names. Every other prescription must agree.
        var patient = patientId ?? lines.Select(l => items.GetValueOrDefault(l.PrescriptionItemId)).OfType<LockedItem>().Select(i => prescriptions[i.PrescriptionId].PatientId).FirstOrDefault(p => p is not null);
        var refused = lines.Select(l => (l.CartLine, Code: Refusal(l, items.GetValueOrDefault(l.PrescriptionItemId)))).Where(l => l.Code is not null).Select(l => new RefusedLine(l.CartLine, l.Code!)).ToList();
        var planned = new Dictionary<Guid, PlannedItem>();
        foreach (var group in lines.Where(l => refused.All(r => r.CartLine != l.CartLine)).GroupBy(l => l.PrescriptionItemId))
        {
            var (item, line, requested) = (items[group.Key], group.First(), group.Sum(l => l.QuantityBaseUnits));
            var (code, excess) = DispensingRules.CheckQuantity(requested, item.Remaining, line.PackSize, line.AllowSplitPack, group.Any(l => l.RoundingReason == DispensingRules.PackRounding));
            if (code is not null)
            {
                refused.AddRange(group.Select(l => new RefusedLine(l.CartLine, code)));
            }
            else
            {
                planned[item.Id] = new PlannedItem(item.Id, prescriptions[item.PrescriptionId].Number, item.Remaining - requested + excess, excess);
            }
        }

        return refused.Count > 0 ? new DispensingCheck(null, [.. refused.OrderBy(r => r.CartLine)]) : new DispensingCheck(new DispensingPlan(patient, planned), []);

        string? Refusal(LinkedLine line, LockedItem? item)
        {
            if (item is null || item.IsRemoved)
            {
                return "PRESCRIPTIONS.NOT_DISPENSABLE";
            }

            var prescription = prescriptions[item.PrescriptionId];
            return prescription.BranchId != context.BranchId ? "PRESCRIPTIONS.BRANCH_MISMATCH"
                : prescription.Status == PrescriptionStatus.Expired ? PrescriptionErrors.Expired.Code

                // A fully dispensed prescription has nothing left, which is what the quantity check says.
                : prescription.Status is not PrescriptionStatus.Verified && !PrescriptionStatus.IsDispensed(prescription.Status) ? "PRESCRIPTIONS.NOT_DISPENSABLE"
                : Validity.IsExpired(prescription.ExpiresOn, context.BusinessDate) ? PrescriptionErrors.Expired.Code
                : item.MedicineId != line.MedicineId ? "PRESCRIPTIONS.MEDICINE_MISMATCH"
                : prescription.PatientId is { } own && own != patient ? "PRESCRIPTIONS.PATIENT_MISMATCH"

                // The medicine can have become controlled after a prescription without a patient was verified (BR-08-014).
                : line.IsControlled && prescription.PatientId is null ? PrescriptionErrors.PatientRequired.Code

                // It became controlled after the refill was started, which would have been refused.
                : line.IsControlled && prescription.FillNumber > 0 ? PrescriptionErrors.RefillControlled.Code
                : null;
        }
    }

    public async Task RecordAsync(
        DbTransaction transaction, DispensingContext context, DispensingPlan plan, Guid saleId, string saleNumber, IReadOnlyList<DispensedBatch> batches, Func<Task<IReadOnlyDictionary<Guid, int>>> readOnHand, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(batches);
        var s = DbSession.Join(transaction, cancellationToken);

        // The excess of an item stands on its last record.
        var records = batches.Select((b, i) => new DispensedRecord(
            Guid.CreateVersion7(), b, batches.Skip(i + 1).Any(later => later.PrescriptionItemId == b.PrescriptionItemId) ? 0 : plan.Items[b.PrescriptionItemId].Excess)).ToList();
        foreach (var (id, batch, excess) in records)
        {
            await s.ExecuteAsync("""
                INSERT INTO prescriptions.dispensing_records (id, organization_id, branch_id, prescription_id, prescription_item_id, sale_id, sale_number, sale_line_id, sale_line_allocation_id, batch_id, batch_number,
                    expiry_date, medicine_id, quantity_base_units, rounding_excess_base_units, fill_number, pharmacist_user_id, pharmacist_name, dispensed_at, business_date)
                SELECT @id, i.organization_id, i.branch_id, i.prescription_id, i.id, @sale, @number, @line, @allocation, @batch, @batchNumber, @expiry, @medicine, @quantity, @excess, p.refills_used, @u, @name, @at, @date
                FROM prescriptions.prescription_items i JOIN prescriptions.prescriptions p ON p.organization_id = i.organization_id AND p.id = i.prescription_id WHERE i.organization_id = @o AND i.id = @item
                """, [.. Who(context), ("id", id), ("item", batch.PrescriptionItemId), ("sale", saleId), ("number", saleNumber), ("line", batch.SaleLineId), ("allocation", batch.SaleLineAllocationId), ("batch", batch.BatchId),
                ("batchNumber", batch.BatchNumber), ("expiry", batch.ExpiryDate), ("medicine", batch.MedicineId), ("quantity", batch.QuantityBaseUnits), ("excess", excess)]);
        }

        await ApplyAsync(s, context, saleId, reversal: false, $"Sale {saleNumber}");
        var entries = await register.AddAsync(s, context, saleId, saleNumber, [.. records.Where(r => r.Batch.IsControlled)], readOnHand);
        foreach (var (id, batch, _) in records)
        {
            await AuditAsync(s, context, id, batch.PrescriptionItemId, batch.SaleLineId, batch.BatchId, batch.QuantityBaseUnits, entries.TryGetValue(id, out var entry) ? entry : null);
        }
    }

    public async Task LockSaleAsync(DbTransaction transaction, Guid organizationId, Guid saleId, CancellationToken cancellationToken)
    {
        var s = DbSession.Join(transaction, cancellationToken);
        var items = await s.QueryAsync("SELECT DISTINCT prescription_item_id FROM prescriptions.dispensing_records WHERE organization_id = @o AND sale_id = @sale", r => r.GetGuid(0), ("o", organizationId), ("sale", saleId));
        await LockRowsAsync(s, organizationId, [.. items]);
    }

    public async Task ReverseAsync(DbTransaction transaction, DispensingContext context, Guid saleId, string saleNumber, Func<Task<IReadOnlyDictionary<Guid, int>>> readOnHand, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var s = DbSession.Join(transaction, cancellationToken);
        var reversed = await s.QueryAsync("""
            INSERT INTO prescriptions.dispensing_records (id, organization_id, branch_id, prescription_id, prescription_item_id, sale_id, sale_number, sale_line_id, sale_line_allocation_id, batch_id, batch_number,
                expiry_date, medicine_id, quantity_base_units, rounding_excess_base_units, fill_number, pharmacist_user_id, pharmacist_name, dispensed_at, business_date, reverses_dispensing_record_id)
            SELECT gen_random_uuid(), organization_id, branch_id, prescription_id, prescription_item_id, sale_id, sale_number, sale_line_id, sale_line_allocation_id, batch_id, batch_number,
                expiry_date, medicine_id, -quantity_base_units, -rounding_excess_base_units, fill_number, @u, @name, @at, @date, id
            FROM prescriptions.dispensing_records WHERE organization_id = @o AND sale_id = @sale AND reverses_dispensing_record_id IS NULL ORDER BY seq
            RETURNING id, reverses_dispensing_record_id, prescription_item_id, sale_line_id, batch_id, quantity_base_units
            """, r => (Id: r.GetGuid(0), Original: r.GetGuid(1), Item: r.GetGuid(2), Line: r.GetGuid(3), Batch: r.GetGuid(4), Quantity: r.GetInt32(5)), [.. Who(context), ("sale", saleId)]);
        if (reversed.Count == 0)
        {
            return;
        }

        await ApplyAsync(s, context, saleId, reversal: true, $"Sale {saleNumber} voided");
        var entries = await register.ReverseAsync(s, context, saleId, reversed.ToDictionary(r => r.Original, r => r.Id), readOnHand);
        foreach (var r in reversed)
        {
            await AuditAsync(s, context, r.Id, r.Item, r.Line, r.Batch, r.Quantity, entries.TryGetValue(r.Id, out var entry) ? entry : null);
        }
    }

    /// <summary>
    /// Every change of a prescription starts with the lock of its row, so cancelling, editing and the expiry job wait too. Both
    /// kinds of rows are locked in the order of their ids, which keeps sales with several prescriptions from blocking each other.
    /// </summary>
    private static async Task<(IReadOnlyDictionary<Guid, LockedPrescription> Prescriptions, IReadOnlyDictionary<Guid, LockedItem> Items)> LockRowsAsync(DbSession s, Guid organizationId, Guid[] itemIds)
    {
        (string, object?)[] key = [("o", organizationId), ("ids", itemIds)];
        var prescriptions = await s.QueryAsync("""
            SELECT id, branch_id, number, status, patient_id, expires_on, refills_used FROM prescriptions.prescriptions
            WHERE organization_id = @o AND id IN (SELECT prescription_id FROM prescriptions.prescription_items WHERE organization_id = @o AND id = ANY(@ids)) ORDER BY id FOR NO KEY UPDATE
            """, r => new LockedPrescription(r.Get<Guid>("id"), r.Get<Guid>("branch_id"), r.Get<string>("number")!, r.Get<string>("status")!, r.Get<Guid?>("patient_id"), r.Get<DateOnly>("expires_on"), r.Get<int>("refills_used")), key);

        // A new statement: it sees what the transactions left that the first one waited for.
        var items = await s.QueryAsync("""
            SELECT id, prescription_id, medicine_id, remaining_quantity_base_units, is_removed FROM prescriptions.prescription_items
            WHERE organization_id = @o AND id = ANY(@ids) ORDER BY id FOR UPDATE
            """, r => new LockedItem(r.Get<Guid>("id"), r.Get<Guid>("prescription_id"), r.Get<Guid?>("medicine_id"), r.Get<int?>("remaining_quantity_base_units") ?? 0, r.Get<bool>("is_removed")), key);
        return (prescriptions.ToDictionary(p => p.Id), items.ToDictionary(i => i.Id));
    }

    /// <summary>
    /// Adds the new records of the sale to the items (a reversal is negative) and derives the status of the prescriptions. The void of
    /// a sale of an earlier fill changes only the records: the items count the present fill, so nothing of it can be dispensed twice.
    /// </summary>
    private static async Task ApplyAsync(DbSession s, DispensingContext context, Guid saleId, bool reversal, string reason)
    {
        await s.ExecuteAsync("""
            UPDATE prescriptions.prescription_items i
            SET dispensed_quantity_base_units = i.dispensed_quantity_base_units + d.quantity, rounding_excess_base_units = i.rounding_excess_base_units + d.excess
            FROM (SELECT r.prescription_item_id, sum(r.quantity_base_units)::integer AS quantity, sum(r.rounding_excess_base_units)::integer AS excess
                  FROM prescriptions.dispensing_records r JOIN prescriptions.prescriptions p ON p.organization_id = r.organization_id AND p.id = r.prescription_id AND p.refills_used = r.fill_number
                  WHERE r.organization_id = @o AND r.sale_id = @sale AND (r.reverses_dispensing_record_id IS NOT NULL) = @reversal GROUP BY r.prescription_item_id) d
            WHERE i.organization_id = @o AND i.id = d.prescription_item_id
            """, ("o", context.OrganizationId), ("sale", saleId), ("reversal", reversal));
        var items = await s.QueryAsync("""
            SELECT p.id, p.status, i.dispensed_quantity_base_units, i.remaining_quantity_base_units
            FROM prescriptions.prescriptions p JOIN prescriptions.prescription_items i ON i.organization_id = p.organization_id AND i.prescription_id = p.id AND NOT i.is_removed
            WHERE p.organization_id = @o AND p.id IN (SELECT prescription_id FROM prescriptions.dispensing_records WHERE organization_id = @o AND sale_id = @sale)
            """, r => (Id: r.GetGuid(0), Status: r.GetString(1), Dispensed: r.GetInt32(2), Remaining: r.GetInt32(3)), ("o", context.OrganizationId), ("sale", saleId));
        foreach (var prescription in items.GroupBy(i => (i.Id, i.Status)))
        {
            var (id, before) = prescription.Key;
            var after = DispensingRules.StatusAfter(before, [.. prescription.Select(i => (i.Dispensed, i.Remaining))]);
            await s.ExecuteAsync("UPDATE prescriptions.prescriptions SET status = @status, updated_at = @at, updated_by = @u WHERE organization_id = @o AND id = @id",
                ("status", after), ("at", context.At), ("u", context.UserId), ("o", context.OrganizationId), ("id", id));
            if (after != before)
            {
                await PrescriptionRecord.AddHistoryAsync(s, context, id, before, after, reason);
            }
        }
    }

    private static (string, object?)[] Who(DispensingContext context)
        => [("o", context.OrganizationId), ("u", context.UserId), ("name", context.UserName), ("at", context.At), ("date", context.BusinessDate)];

    private static Task AuditAsync(DbSession s, DispensingContext context, Guid recordId, Guid prescriptionItemId, Guid saleLineId, Guid batchId, int quantity, Guid? registerEntryId)
    {
        var none = new HashSet<string>();
        var actor = new Actor(context.UserId, context.OrganizationId, Guid.Empty, context.UserName, none, none, false, [], false, context.CorrelationId); // only for the log: it has no permissions
        return s.AuditAsync(actor, registerEntryId is null ? "PRESCRIPTIONS.DISPENSED" : "PRESCRIPTIONS.CONTROLLED_DISPENSED", "DispensingRecord", recordId,
            after: new { prescriptionItemId, saleLineId, batchId, quantity, pharmacistId = context.UserId, registerEntryId }, branchId: context.BranchId);
    }
}

/// <param name="Excess">Dispensed above the rest of the item (FR-08-033).</param>
public sealed record DispensedRecord(Guid Id, DispensedBatch Batch, int Excess);
