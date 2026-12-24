using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Deactivates, reactivates and deletes medicines (US-03-10). An inactive medicine keeps its stock, barcodes and history.</summary>
public sealed class MedicineLifecycleService(Db db, IMedicineStockProbe stock)
{
    public async Task<Result<MedicineDetail>> DeactivateAsync(Actor actor, Guid id, string? reason, bool acknowledgeStock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Reason(reason);
        if (errors.ToError() is { } invalid)
        {
            return Result<MedicineDetail>.Failure(invalid);
        }

        return await db.ChangeMedicineAsync(actor, id, null, async (s, current) =>
        {
            if (current.Status == "Inactive")
            {
                return null;
            }

            var onHand = (await stock.GetStockAsync(s.Transaction!, actor.OrganizationId, id, s.Ct)).OnHand;
            if (onHand > 0 && !acknowledgeStock)
            {
                return CatalogErrors.MedicineHasStock;
            }

            await s.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive', deactivated_at = now(), deactivated_by = @u, deactivation_reason = @r WHERE organization_id = @o AND id = @id",
                ("u", actor.UserId), ("r", reason.Clean()), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "CATALOG.MEDICINE_DEACTIVATED", "Medicine", id, new { current.Status }, new { status = "Inactive", reason = reason.Clean(), onHand });
            return null;
        }, ct, requireMatch: false);
    }

    public Task<Result<MedicineDetail>> ReactivateAsync(Actor actor, Guid id, CancellationToken ct)
        => db.ChangeMedicineAsync(actor, id, null, async (s, current) =>
        {
            if (current.Status == "Active")
            {
                return null;
            }

            await s.ExecuteAsync("UPDATE catalog.medicines SET status = 'Active', deactivated_at = NULL, deactivated_by = NULL, deactivation_reason = NULL WHERE organization_id = @o AND id = @id",
                ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "CATALOG.MEDICINE_REACTIVATED", "Medicine", id, new { current.Status, current.DeactivationReason }, new { status = "Active" });
            return null;
        }, ct, requireMatch: false);

    /// <summary>
    /// Deletes a medicine created by mistake, with its own catalog rows. Batches, document lines and dispensing records
    /// refer to it by foreign key, so the database refuses the deletion of a used medicine (BR-G-33). The audit entry
    /// keeps a copy.
    /// </summary>
    public async Task<Result> DeleteAsync(Actor actor, Guid id, CancellationToken ct)
        => await db.WriteAsync(async s =>
        {
            if (await MedicineReader.FindAsync(s, actor, id, forUpdate: true) is not { } medicine)
            {
                return Result<bool>.Failure(CatalogErrors.MedicineNotFound);
            }

            await s.ExecuteAsync("DELETE FROM catalog.medicines WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "CATALOG.MEDICINE_DELETED", "Medicine", id, before: medicine);
            return Result<bool>.Success(true);
        }, ct, CatalogErrors.MedicineInUse);
}
