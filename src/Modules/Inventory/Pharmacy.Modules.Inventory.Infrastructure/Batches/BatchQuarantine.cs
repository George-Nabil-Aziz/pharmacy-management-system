using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Batches;

/// <param name="RecallReference">Number of the letter or notice, at most 100 characters.</param>
public sealed record QuarantineInput(string? Reason, string? RecallReference);

public sealed record ReleaseInput(string? Reason);

/// <param name="BatchNumber">As printed; it is normalized here.</param>
public sealed record RecallInput(Guid? MedicineId, string? BatchNumber, string? Reason, string? RecallReference);

/// <param name="WasQuarantined">It was blocked before the recall and keeps its own reason.</param>
public sealed record RecalledBatch(Guid BranchId, string BranchName, Guid BatchId, DateOnly ExpiryDate, int OnHand, int Reserved, bool WasQuarantined);

public sealed record RecallResult(Guid MedicineId, string BatchNumber, IReadOnlyList<RecalledBatch> Batches);

/// <summary>
/// Blocks a batch from sale and releases it again, or blocks a batch number everywhere (US-04-17). No stock moves. The balance
/// is locked, so a sale takes the batch either before or not at all; the medicine is locked too, so no receipt can add the
/// number at the same moment. Reserved stock stays reserved: a draft return to the supplier is where such stock should go.
/// </summary>
public sealed class BatchQuarantine(Db db, StockContexts contexts, IMedicineLocks medicineLocks, BatchQueries batches, IBranchDirectory branches)
{
    private const string Event = "INVENTORY.BATCH_STATUS_CHANGED";
    private const int MaxReference = 100;

    private static readonly Error NeedsAllBranches = new("IDENTITY.PERMISSION_DENIED", "Only users of all branches may recall a batch number.", ErrorKind.Forbidden);

    public Task<Result<BatchView>> QuarantineAsync(Actor actor, Guid branchId, Guid id, QuarantineInput input, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Reason("reason", input.Reason);
        errors.AddIf(input.RecallReference.Clean()?.Length > MaxReference, "recallReference", "COMMON.MAX_LENGTH");
        return ChangeAsync(actor, branchId, id, errors, async (s, context, stock) =>
        {
            if (stock.Facts.IsQuarantined)
            {
                return InventoryErrors.InvalidTransition(BatchStatus.Quarantined);
            }

            await BlockAsync(s, actor, context.At, [(branchId, stock)], context.BusinessDate, input.Reason.Clean()!, input.RecallReference.Clean());
            return null;
        }, ct);
    }

    /// <summary>The status follows from the date and the stock of now: what expired meanwhile is expired (US-04-17-AC2).</summary>
    public Task<Result<BatchView>> ReleaseAsync(Actor actor, Guid branchId, Guid id, ReleaseInput input, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Reason("reason", input.Reason);
        return ChangeAsync(actor, branchId, id, errors, async (s, context, stock) =>
        {
            var status = BatchStatus.Derive(false, stock.Facts.ExpiryDate, stock.OnHand, context.BusinessDate);
            if (!stock.Facts.IsQuarantined)
            {
                return InventoryErrors.InvalidTransition(status);
            }

            var before = (await s.FirstAsync("SELECT quarantine_reason, recall_reference FROM inventory.batches WHERE organization_id = @o AND id = @id",
                r => new { Status = BatchStatus.Quarantined, Reason = r.Get<string>("quarantine_reason"), RecallReference = r.Get<string>("recall_reference") }, ("o", actor.OrganizationId), ("id", id)))!;
            await s.ExecuteAsync("""
                UPDATE inventory.batches SET quarantined_at = NULL, quarantined_by = NULL, quarantine_reason = NULL, recall_reference = NULL, status = @status WHERE organization_id = @o AND id = @id
                """, ("status", status), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, Event, "Batch", id, before, new { status, reason = input.Reason.Clean(), stock.OnHand }, branchId);
            return null;
        }, ct);
    }

    /// <summary>Blocks every batch of the medicine with this number, in all branches or in none (US-04-17-AC4). Empty batches too: a voided sale can fill them again.</summary>
    public async Task<Result<RecallResult>> RecallAsync(Actor actor, RecallInput input, IdempotentRequest request, CancellationToken ct)
    {
        if (!actor.AllBranches)
        {
            return Result<RecallResult>.Failure(NeedsAllBranches);
        }

        var number = BatchFormat.NormalizeNumber(input.BatchNumber);
        var errors = new FieldErrors();
        errors.AddIf(input.MedicineId is null, "medicineId", "COMMON.REQUIRED");
        errors.AddIf(!BatchFormat.IsValidNumber(number), "batchNumber", "INVENTORY.BATCH_NUMBER_INVALID");
        errors.Reason("reason", input.Reason);
        errors.AddIf(input.RecallReference.Clean()?.Length > MaxReference, "recallReference", "COMMON.MAX_LENGTH");
        if (errors.ToError() is { } invalid)
        {
            return Result<RecallResult>.Failure(invalid);
        }

        var places = (await branches.ListAsync(actor.OrganizationId, ct)).ToDictionary(b => b.Id);
        var now = await contexts.CreateAsync(actor, places.Keys.First(), ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            await medicineLocks.LockAsync(s.Transaction!, actor.OrganizationId, [input.MedicineId!.Value], s.Ct);
            (string, object?)[] parameters = [("o", actor.OrganizationId), ("m", input.MedicineId), ("number", number)];
            var found = await s.QueryAsync("SELECT id, branch_id FROM inventory.batches WHERE organization_id = @o AND medicine_id = @m AND batch_number = @number", r => (Id: r.GetGuid(0), Branch: r.GetGuid(1)), parameters);
            if (found.Count == 0)
            {
                return Result<RecallResult>.Failure(InventoryErrors.NotFound);
            }

            var branchOf = found.ToDictionary(b => b.Id, b => b.Branch);
            var stock = await StockLedger.LockEverywhereAsync(s, actor.OrganizationId, [.. branchOf.Keys]);
            await BlockAsync(s, actor, now.At, [.. stock.Batches.Where(b => !b.Facts.IsQuarantined).Select(b => (branchOf[b.Facts.Id], b))], now.BusinessDate, input.Reason.Clean()!, input.RecallReference.Clean());
            return Result<RecallResult>.Success(new RecallResult(input.MedicineId.Value, number,
                [.. stock.Batches.Select(b => new RecalledBatch(branchOf[b.Facts.Id], places[branchOf[b.Facts.Id]].Name, b.Facts.Id, b.Facts.ExpiryDate, b.OnHand, b.Reserved, b.Facts.IsQuarantined))
                    .OrderBy(b => b.BranchName, StringComparer.Ordinal).ThenBy(b => b.ExpiryDate).ThenBy(b => b.BatchId)]));
        }, ct);
    }

    private static async Task BlockAsync(DbSession s, Actor actor, DateTimeOffset at, IReadOnlyList<(Guid BranchId, BatchStock Stock)> stock, DateOnly businessDate, string reason, string? reference)
    {
        await s.ExecuteAsync("""
            UPDATE inventory.batches SET quarantined_at = @at, quarantined_by = @u, quarantine_reason = @reason, recall_reference = @reference, status = 'Quarantined' WHERE organization_id = @o AND id = ANY(@ids)
            """, ("at", at.UtcDateTime), ("u", actor.UserId), ("reason", reason), ("reference", reference), ("o", actor.OrganizationId), ("ids", stock.Select(b => b.Stock.Facts.Id).ToArray()));
        await s.AuditManyAsync(stock.Select(b => AuditExtensions.Entry(actor, Event, "Batch", b.Stock.Facts.Id,
            new { status = BatchStatus.Derive(false, b.Stock.Facts.ExpiryDate, b.Stock.OnHand, businessDate) },
            new { status = BatchStatus.Quarantined, reason, recallReference = reference, b.Stock.OnHand, b.Stock.Reserved }, b.BranchId)));
    }

    private async Task<Result<BatchView>> ChangeAsync(Actor actor, Guid branchId, Guid id, FieldErrors errors, Func<DbSession, StockContext, BatchStock, Task<Error?>> change, CancellationToken ct)
    {
        if (errors.ToError() is { } invalid)
        {
            return Result<BatchView>.Failure(invalid);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        var changed = await db.TransactAsync(async s =>
        {
            await medicineLocks.LockAsync(s.Transaction!, actor.OrganizationId, await InventoryLedger.MedicinesOfAsync(s, context, [id]), s.Ct);
            var error = (await StockLedger.LockAsync(s, context, [id])).Find(id) is { } stock ? await change(s, context, stock) : InventoryErrors.NotFound;
            return error is null ? Result.Success() : Result.Failure(error);
        }, ct);
        return changed.IsSuccess ? await batches.GetAsync(actor, branchId, id, ct) : Result<BatchView>.Failure(changed.Error!);
    }
}
