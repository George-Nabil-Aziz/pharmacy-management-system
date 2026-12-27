using System.Text.Json.Nodes;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

/// <summary>The items of a prescription (US-08-04). They share the ETag of the prescription.</summary>
public sealed class PrescriptionItemService(PrescriptionChanges changes, ICatalogQueries catalog, TimeProvider clock)
{
    private const int MaxItems = 30;

    private sealed record StoredItem(ItemInput Input, bool Resolved);

    public async Task<Result<ItemView>> AddAsync(BranchAccess access, Guid prescriptionId, ItemInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var item = input.Clean();
        if (Check(item) is { } invalid)
        {
            return Result<ItemView>.Failure(invalid);
        }

        var result = await changes.EditAsync(access, prescriptionId, ifMatch, async (s, prescription) =>
        {
            var error = await InsertAsync(s, access, prescriptionId, [item], _ => "medicineId");
            if (error is null)
            {
                await prescription.MarkEditedAsync(s, access, clock.GetUtcNow());
                await PrescriptionChanges.AuditAsync(s, access, prescriptionId, ["items"]);
            }

            return error;
        }, ct);
        return result.IsSuccess ? Result<ItemView>.Success(result.Value!.Items[^1]) : Result<ItemView>.Failure(result.Error!);
    }

    public async Task<Result<ItemView>> UpdateAsync(BranchAccess access, Guid prescriptionId, Guid itemId, JsonObject body, string ifMatch, CancellationToken ct)
        => Item(itemId, await changes.EditAsync(access, prescriptionId, ifMatch, async (s, prescription) =>
        {
            if (await FindAsync(s, access, prescriptionId, itemId) is not { } before)
            {
                return PrescriptionErrors.NotFound;
            }

            var patched = PatchBody.Apply(before.Input, body);
            if (!patched.IsSuccess)
            {
                return patched.Error;
            }

            var item = patched.Value!.Clean();
            var (medicine, error) = Check(item) is { } invalid ? (null, invalid) : await FindMedicineAsync(s, access, item.MedicineId, mustBeActive: item.MedicineId != before.Input.MedicineId);
            if (error is not null)
            {
                return error;
            }

            // The text of the doctor is kept with every medicine that is chosen for it; who resolved it only as long as the medicine stays.
            var keepsResolution = before.Resolved && item.MedicineId == before.Input.MedicineId;
            await s.ExecuteAsync("""
                UPDATE prescriptions.prescription_items SET medicine_id = @medicine, prescribed_quantity_base_units = @base, dosage = @dosage, frequency = @frequency, duration_days = @days,
                    route = @route, instructions = @instructions, prescribed_quantity = @quantity, prescribed_unit = @unit,
                    free_text_medicine_name = CASE WHEN @medicine::uuid IS NOT NULL THEN free_text_medicine_name ELSE @text END,
                    resolved_by = CASE WHEN @keep THEN resolved_by END, resolved_at = CASE WHEN @keep THEN resolved_at END
                WHERE organization_id = @o AND id = @id
                """, [("o", access.Actor.OrganizationId), ("id", itemId), ("keep", keepsResolution), .. Values(item, medicine)]);
            await prescription.MarkEditedAsync(s, access, clock.GetUtcNow());
            await PrescriptionChanges.AuditAsync(s, access, prescriptionId, AuditDiff.Of(before.Input.Fields(), item.Fields()).After.Keys, itemId);
            return null;
        }, ct));

    /// <summary>Gives a free-text item its catalog medicine and keeps the text as it was written (FR-08-019).</summary>
    public async Task<Result<ItemView>> ResolveAsync(BranchAccess access, Guid prescriptionId, Guid itemId, Guid? medicineId, string ifMatch, CancellationToken ct)
        => Item(itemId, await changes.EditAsync(access, prescriptionId, ifMatch, async (s, prescription) =>
        {
            if (medicineId is null)
            {
                return Errors.Validation(("medicineId", "COMMON.REQUIRED"));
            }

            var item = await FindAsync(s, access, prescriptionId, itemId);
            if (item is null || item.Input.MedicineId is not null)
            {
                return item is null ? PrescriptionErrors.NotFound : PrescriptionErrors.InvalidStatus;
            }

            var (medicine, error) = await FindMedicineAsync(s, access, medicineId, mustBeActive: true);
            if (error is not null)
            {
                return error;
            }

            var now = clock.GetUtcNow();
            await s.ExecuteAsync("""
                UPDATE prescriptions.prescription_items SET medicine_id = @medicine, prescribed_quantity_base_units = @base, resolved_by = @u, resolved_at = @now
                WHERE organization_id = @o AND id = @id
                """, ("medicine", medicineId), ("base", ItemQuantity.ToBaseUnits(item.Input.PrescribedQuantity!.Value, item.Input.PrescribedUnit!, medicine!.PackSize)),
                ("u", access.Actor.UserId), ("now", now), ("o", access.Actor.OrganizationId), ("id", itemId));
            await prescription.MarkEditedAsync(s, access, now);
            await PrescriptionChanges.AuditAsync(s, access, prescriptionId, ["medicineId"], itemId);
            return null;
        }, ct));

    /// <summary>Takes an item off the prescription; the row stays stored (BR-08-016).</summary>
    public async Task<Result<ItemView>> RemoveAsync(BranchAccess access, Guid prescriptionId, Guid itemId, string ifMatch, CancellationToken ct)
        => Item(itemId, await changes.EditAsync(access, prescriptionId, ifMatch, async (s, prescription) =>
        {
            if (await FindAsync(s, access, prescriptionId, itemId) is null)
            {
                return PrescriptionErrors.NotFound;
            }

            await s.ExecuteAsync("UPDATE prescriptions.prescription_items SET is_removed = true WHERE organization_id = @o AND id = @id", ("o", access.Actor.OrganizationId), ("id", itemId));
            await prescription.MarkEditedAsync(s, access, clock.GetUtcNow());
            await PrescriptionChanges.AuditAsync(s, access, prescriptionId, ["isRemoved"], itemId);
            return null;
        }, ct));

    /// <summary>Adds checked items to a prescription that the caller has created or locked.</summary>
    /// <param name="field">Name of the medicine field of the n-th item in the request.</param>
    internal async Task<Error?> InsertAsync(DbSession s, BranchAccess access, Guid prescriptionId, IReadOnlyList<ItemInput> items, Func<int, string> field)
    {
        (string, object?)[] scope = [("o", access.Actor.OrganizationId), ("p", prescriptionId)];
        if (await s.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @p AND NOT is_removed", scope) + items.Count > MaxItems)
        {
            return PrescriptionErrors.ItemLimitReached;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var (medicine, error) = await FindMedicineAsync(s, access, items[i].MedicineId, mustBeActive: true, field(i));
            if (error is not null)
            {
                return error;
            }

            // A line number is never used again, so removed items count too.
            await s.ExecuteAsync("""
                INSERT INTO prescriptions.prescription_items (id, organization_id, branch_id, prescription_id, line_no, medicine_id, free_text_medicine_name, prescribed_quantity_base_units,
                    dosage, frequency, duration_days, route, instructions, prescribed_quantity, prescribed_unit)
                VALUES (@id, @o, @b, @p, (SELECT COALESCE(max(line_no), 0) + 1 FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @p),
                    @medicine, @text, @base, @dosage, @frequency, @days, @route, @instructions, @quantity, @unit)
                """, [("id", Guid.CreateVersion7()), ("b", access.BranchId), .. scope, .. Values(items[i], medicine)]);
        }

        return null;
    }

    private static Error? Check(ItemInput item)
    {
        var errors = new FieldErrors();
        item.Check(errors);
        return errors.ToError();
    }

    private static Result<ItemView> Item(Guid itemId, Result<PrescriptionView> result)
        => result.IsSuccess
            ? Result<ItemView>.Success(result.Value!.Items.Concat(result.Value.RemovedItems).Single(i => i.Id == itemId))
            : Result<ItemView>.Failure(result.Error!);

    private async Task<(CatalogMedicine? Medicine, Error? Error)> FindMedicineAsync(DbSession s, BranchAccess access, Guid? medicineId, bool mustBeActive, string field = "medicineId")
    {
        if (medicineId is not { } id)
        {
            return (null, null);
        }

        var medicine = (await catalog.GetMedicinesAsync(access.Actor.OrganizationId, access.BranchId, [id], s.Transaction, s.Ct)).GetValueOrDefault(id);
        return medicine is null || (mustBeActive && !medicine.IsActive)
            ? (null, PrescriptionErrors.MedicineInvalid with { FieldErrors = new Dictionary<string, string[]> { [field] = [PrescriptionErrors.MedicineInvalid.Code] } })
            : (medicine, null);
    }

    private static Task<StoredItem?> FindAsync(DbSession s, BranchAccess access, Guid prescriptionId, Guid itemId)
        => s.FirstAsync("SELECT * FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @p AND id = @id AND NOT is_removed", r =>
        {
            var medicineId = r.Get<Guid?>("medicine_id");
            return new StoredItem(new ItemInput(medicineId, medicineId is null ? r.Get<string>("free_text_medicine_name") : null, r.Get<string>("dosage"), r.Get<string>("frequency"),
                r.Get<int?>("duration_days"), r.Get<string>("route"), r.Get<string>("instructions"), r.Get<int>("prescribed_quantity"), r.Get<string>("prescribed_unit")), r.Get<Guid?>("resolved_by") is not null);
        }, ("o", access.Actor.OrganizationId), ("p", prescriptionId), ("id", itemId));

    private static (string, object?)[] Values(ItemInput item, CatalogMedicine? medicine) =>
    [
        ("medicine", item.MedicineId), ("text", item.FreeTextMedicineName),
        ("base", medicine is null ? null : ItemQuantity.ToBaseUnits(item.PrescribedQuantity!.Value, item.PrescribedUnit!, medicine.PackSize)),
        ("dosage", item.Dosage), ("frequency", item.Frequency), ("days", item.DurationDays), ("route", item.Route), ("instructions", item.Instructions),
        ("quantity", item.PrescribedQuantity), ("unit", item.PrescribedUnit),
    ];
}
