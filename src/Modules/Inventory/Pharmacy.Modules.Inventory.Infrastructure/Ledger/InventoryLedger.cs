using System.Data.Common;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <summary>Stock changes for documents of other modules (US-04-03).</summary>
public sealed class InventoryLedger(StockContexts contexts, IMedicineLocks medicines) : IInventoryLedger
{
    public Task<StockContext> PrepareAsync(Guid organizationId, Guid branchId, Guid userId, string correlationId, CancellationToken cancellationToken)
        => contexts.CreateAsync(organizationId, branchId, userId, correlationId, cancellationToken);

    public async Task<InboundResult> ReceiveAsync(DbTransaction transaction, StockContext context, Guid documentId, IReadOnlyList<InboundLine> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        var result = await ReceiveAsync(DbSession.Join(transaction, cancellationToken), context, documentId, lines);
        return new InboundResult(result.Value ?? [], result.Error?.ToFailure());
    }

    private async Task<Result<IReadOnlyList<Guid>>> ReceiveAsync(DbSession s, StockContext context, Guid documentId, IReadOnlyList<InboundLine> lines)
    {
        var errors = new FieldErrors();
        for (var i = 0; i < lines.Count; i++)
        {
            errors.Batch($"lines[{i}].", BatchFormat.NormalizeNumber(lines[i].BatchNumber), lines[i].ExpiryDate, lines[i].UnitCost, context, allowExpired: false);
            errors.Quantity($"lines[{i}].quantity", lines[i].Quantity);
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<IReadOnlyList<Guid>>.Failure(invalid);
        }

        var locked = await medicines.LockAsync(s.Transaction!, context.OrganizationId, [.. lines.Select(l => l.MedicineId)], s.Ct);
        if (CheckMedicines(locked, lines.Select(l => (l.MedicineId, l.PackSize))) is { } refused)
        {
            return Result<IReadOnlyList<Guid>>.Failure(refused);
        }

        var keys = lines.Select(l => new BatchKey(l.MedicineId, BatchFormat.NormalizeNumber(l.BatchNumber), l.ExpiryDate, l.UnitCost, l.SupplierId)).ToList();
        if (await InboundBatches.CheckQuarantineAsync(s, context, keys) is { } blocked)
        {
            return Result<IReadOnlyList<Guid>>.Failure(blocked);
        }

        var batches = await InboundBatches.FindOrCreateAsync(s, context, keys);
        if (!batches.IsSuccess)
        {
            return Result<IReadOnlyList<Guid>>.Failure(batches.Error!);
        }

        IReadOnlyList<Guid> ids = [.. keys.Select(k => batches.Value![k])];
        var stock = await StockLedger.LockAsync(s, context, ids);
        var error = await StockLedger.PostAsync(s, context, stock, documentId, [.. lines.Select((l, i) => new Posting(ids[i], MovementType.Receipt, l.Quantity, l.LineId))]);
        return error is null ? Result<IReadOnlyList<Guid>>.Success(ids) : Result<IReadOnlyList<Guid>>.Failure(error);
    }

    public async Task<StockFailure?> IssueAsync(DbTransaction transaction, StockContext context, StockIssue type, Guid documentId, IReadOnlyList<BatchQuantity> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var s = DbSession.Join(transaction, cancellationToken);
        var stock = await StockLedger.LockAsync(s, context, [.. lines.Select(l => l.BatchId)]);
        return (await PostAsync(s, context, stock, type == StockIssue.Sale ? MovementType.Sale : MovementType.ReceiptReversal, documentId, lines))?.ToFailure();
    }

    public async Task<StockFailure?> ReturnAsync(DbTransaction transaction, StockContext context, StockReturn type, Guid documentId, IReadOnlyList<BatchQuantity> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        var s = DbSession.Join(transaction, cancellationToken);
        var ids = lines.Select(l => l.BatchId).ToArray();
        await medicines.LockAsync(transaction, context.OrganizationId, await MedicinesOfAsync(s, context, ids), cancellationToken);
        var stock = await StockLedger.LockAsync(s, context, ids);
        if (type == StockReturn.SalesReturn)
        {
            foreach (var batch in stock.Batches)
            {
                if (batch.Facts.IneligibleReason(context.BusinessDate, context.DoNotSellThrough) is { } reason)
                {
                    return InventoryErrors.BatchNotSellable(batch.Facts.Id, reason).ToFailure();
                }
            }
        }

        return (await PostAsync(s, context, stock, type == StockReturn.SaleVoid ? MovementType.SaleVoid : MovementType.SalesReturn, documentId, lines))?.ToFailure();
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetOnHandAsync(DbTransaction transaction, StockContext context, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(medicineIds);
        return medicineIds.Count == 0 ? new Dictionary<Guid, int>() : (await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT n.id, COALESCE(sum(l.on_hand), 0)::integer FROM unnest(@ids) AS n (id)
            LEFT JOIN inventory.batch_balances l ON l.organization_id = @o AND l.branch_id = @b AND l.medicine_id = n.id GROUP BY n.id
            """, r => (Id: r.GetGuid(0), OnHand: r.GetInt32(1)), ("o", context.OrganizationId), ("b", context.BranchId), ("ids", medicineIds.Distinct().ToArray()))).ToDictionary(m => m.Id, m => m.OnHand);
    }

    /// <summary>The medicines of batches that will get stock back; they are locked before the balances.</summary>
    internal static Task<List<Guid>> MedicinesOfAsync(DbSession s, StockContext context, Guid[] batchIds)
        => s.QueryAsync("SELECT DISTINCT medicine_id FROM inventory.batches WHERE organization_id = @o AND branch_id = @b AND id = ANY(@ids)", r => r.GetGuid(0),
            ("o", context.OrganizationId), ("b", context.BranchId), ("ids", batchIds));

    /// <summary>New stock needs an active medicine, and quantities that were calculated with its present pack size (BR-03-006).</summary>
    internal static Error? CheckMedicines(IReadOnlyDictionary<Guid, LockedMedicine> locked, IEnumerable<(Guid MedicineId, int PackSize)> lines)
    {
        foreach (var (medicineId, packSize) in lines)
        {
            if (!locked.TryGetValue(medicineId, out var medicine))
            {
                return InventoryErrors.NotFound;
            }

            if (!medicine.IsActive)
            {
                return InventoryErrors.MedicineInactive(medicineId);
            }

            if (medicine.PackSize != packSize)
            {
                return InventoryErrors.PackSizeChanged(medicineId);
            }
        }

        return null;
    }

    private static async Task<Error?> PostAsync(DbSession s, StockContext context, LockedStock stock, MovementType type, Guid documentId, IReadOnlyList<BatchQuantity> lines)
        => lines.Any(l => stock.Find(l.BatchId) is null)
            ? InventoryErrors.NotFound
            : await StockLedger.PostAsync(s, context, stock, documentId, [.. lines.Select(l => new Posting(l.BatchId, type, l.Quantity, l.LineId))]);
}

internal static class Failures
{
    public static StockFailure ToFailure(this Error error)
        => new(error.Code, error.Message, Enum.Parse<StockFailureKind>(error.Kind.ToString()), error.FieldErrors, error.Extensions);
}
