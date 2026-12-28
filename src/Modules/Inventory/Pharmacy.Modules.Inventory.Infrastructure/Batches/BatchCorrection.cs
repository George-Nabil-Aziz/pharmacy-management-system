using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Batches;

/// <param name="BatchNumber">Leave out what does not change.</param>
/// <param name="Expiry">A date or a month such as <c>09/2027</c>.</param>
public sealed record BatchMetadataInput(string? BatchNumber, string? Expiry, string? Reason);

/// <param name="SellingPriceOverride">Price of a pack; null removes the override.</param>
public sealed record BatchPriceInput(decimal? SellingPriceOverride);

/// <summary>Corrects typing mistakes of a new batch and sets its own selling price (US-04-14).</summary>
public sealed class BatchCorrection(Db db, StockContexts contexts, IMedicineLocks medicineLocks, BatchQueries batches)
{
    /// <summary>Whoever gives a batch a price of its own needs it, here and in an adjustment (BR-04-036).</summary>
    internal const string PricePermission = "catalog.prices.update";

    /// <summary>
    /// Changes the number or expiry date of a batch that has only its first movement. Later the label is part of the history of
    /// sales, and stock is moved with a reclassification instead (BR-04-017). So is expired stock that turns out to be sellable,
    /// because that needs a second person (BR-04-035).
    /// </summary>
    public async Task<Result<BatchView>> CorrectAsync(Actor actor, Guid branchId, Guid id, BatchMetadataInput input, string? ifMatch, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await ChangeAsync(actor, context, id, ifMatch, async (s, stock) =>
        {
            var before = stock.Facts;
            var number = input.BatchNumber.Clean() is { } typed ? BatchFormat.NormalizeNumber(typed) : before.BatchNumber;
            var expiry = input.Expiry.Clean() is { } text ? BatchFormat.ParseExpiry(text) : before.ExpiryDate;
            var errors = new FieldErrors();
            errors.Batch("", number, expiry, before.UnitCost, context, allowExpired: true);
            errors.Reason("reason", input.Reason);
            if (errors.ToError() is { } invalid)
            {
                return invalid;
            }

            // The people who count look for the label that is in their list (FR-04-041).
            var isCounted = await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inventory.stocktake_lines WHERE organization_id = @o AND batch_id = @id AND in_progress)", ("o", actor.OrganizationId), ("id", id));
            if (stock.LastSequence > 1 || isCounted)
            {
                return InventoryErrors.BatchMetadataLocked;
            }

            if (before.ExpiryDate <= context.BusinessDate && expiry > context.BusinessDate)
            {
                return InventoryErrors.ExpiredBatchNeedsAdjustment;
            }

            if (await FindConflictAsync(s, context, before, number, expiry!.Value) is { } conflict)
            {
                return conflict;
            }

            // The expiry job may report the batch again, with its new date.
            await s.ExecuteAsync("""
                UPDATE inventory.batches SET batch_number = @number, expiry_date = @expiry, status = @status, near_expiry_reported_on = NULL, expired_reported_on = NULL
                WHERE organization_id = @o AND id = @id
                """, ("number", number), ("expiry", expiry), ("status", BatchStatus.Derive(before.IsQuarantined, expiry.Value, stock.OnHand, context.BusinessDate)), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "INVENTORY.BATCH_METADATA_UPDATED", "Batch", id, new { before.BatchNumber, before.ExpiryDate },
                new { batchNumber = number, expiryDate = expiry, reason = input.Reason.Clean() }, branchId);
            return null;
        }, ct);
    }

    /// <summary>The price of a pack from this batch only, for example the older price printed on it (BR-04-012).</summary>
    public async Task<Result<BatchView>> SetPriceAsync(Actor actor, Guid branchId, Guid id, BatchPriceInput input, string? ifMatch, CancellationToken ct)
    {
        if (!actor.Can(PricePermission))
        {
            return Result<BatchView>.Failure(InventoryErrors.PriceNotPermitted);
        }

        var errors = new FieldErrors();
        errors.SellingPrice("sellingPriceOverride", input.SellingPriceOverride);
        if (errors.ToError() is { } invalid)
        {
            return Result<BatchView>.Failure(invalid);
        }

        return await ChangeAsync(actor, await contexts.CreateAsync(actor, branchId, ct), id, ifMatch, async (s, stock) =>
        {
            await s.ExecuteAsync("UPDATE inventory.batches SET selling_price_override = @price WHERE organization_id = @o AND id = @id", ("price", input.SellingPriceOverride), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "INVENTORY.BATCH_METADATA_UPDATED", "Batch", id, new { stock.Facts.SellingPriceOverride }, new { input.SellingPriceOverride }, branchId);
            return null;
        }, ct);
    }

    /// <summary>Locks the medicine and the balance, so a sale or a receipt sees the batch either before or after the change.</summary>
    private async Task<Result<BatchView>> ChangeAsync(Actor actor, StockContext context, Guid id, string? ifMatch, Func<DbSession, BatchStock, Task<Error?>> change, CancellationToken ct)
    {
        var changed = await db.TransactAsync(async s =>
        {
            await medicineLocks.LockAsync(s.Transaction!, actor.OrganizationId, await InventoryLedger.MedicinesOfAsync(s, context, [id]), s.Ct);
            if ((await StockLedger.LockAsync(s, context, [id])).Find(id) is not { } stock)
            {
                return Result.Failure(InventoryErrors.NotFound);
            }

            var etag = $"\"{await s.ScalarAsync<string>("SELECT xmin::text FROM inventory.batches WHERE id = @id", ("id", id))}\"";
            var error = ifMatch is null ? Errors.PreconditionRequired : ifMatch != etag ? Errors.Concurrency : await change(s, stock);
            return error is null ? Result.Success() : Result.Failure(error);
        }, ct);
        return changed.IsSuccess ? await batches.GetAsync(actor, context.BranchId, id, ct) : Result<BatchView>.Failure(changed.Error!);
    }

    private static async Task<Error?> FindConflictAsync(DbSession s, StockContext context, BatchFacts batch, string number, DateOnly expiry)
    {
        var others = await s.QueryAsync("""
            SELECT o.expiry_date, o.unit_cost = b.unit_cost AND o.supplier_id IS NOT DISTINCT FROM b.supplier_id, o.quarantined_at IS NOT NULL FROM inventory.batches o JOIN inventory.batches b ON b.id = @id
            WHERE o.organization_id = @o AND o.branch_id = @b AND o.medicine_id = b.medicine_id AND o.batch_number = @number AND o.id <> b.id
            """, r => (Expiry: r.GetFieldValue<DateOnly>(0), Same: r.GetBoolean(1), IsQuarantined: r.GetBoolean(2)), ("id", batch.Id), ("o", context.OrganizationId), ("b", context.BranchId), ("number", number));
        return !batch.IsQuarantined && others.Exists(b => b.IsQuarantined) ? InventoryErrors.BatchQuarantined([new { medicineId = batch.MedicineId, batchNumber = number }])
            : others.Exists(b => b.Expiry == expiry && b.Same) ? InventoryErrors.BatchExists
            : others.Count > 0 && others.TrueForAll(b => b.Expiry != expiry) ? InventoryErrors.ExpiryMismatch(batch.MedicineId, number, others[0].Expiry) : null;
    }
}
