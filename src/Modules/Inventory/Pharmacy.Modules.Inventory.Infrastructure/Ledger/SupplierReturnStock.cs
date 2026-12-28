using System.Data.Common;
using System.Text.Json;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <summary>Reserves and issues the stock of returns to suppliers (US-05-16, US-05-17).</summary>
public sealed class SupplierReturnStock(Db db) : ISupplierReturnStock
{
    private const string DocumentType = "SupplierReturn";

    private sealed record Held(Guid BatchId, int Quantity, bool IsManual);

    public async Task<IReadOnlyList<ReturnableBatch>> FindAsync(StockContext context, Guid supplierId, Guid? medicineId, DateOnly? expiresThrough, Guid? returnId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT t.*, t.on_hand - t.reserved + COALESCE(r.quantity, 0) AS available
            FROM ({StockLedger.SelectStock} AND b.supplier_id = @supplier AND (@medicine::uuid IS NULL OR b.medicine_id = @medicine) AND (@through::date IS NULL OR b.expiry_date <= @through)) t
            LEFT JOIN inventory.stock_reservations r ON r.document_id = @return AND r.batch_id = t.id
            WHERE t.on_hand - t.reserved + COALESCE(r.quantity, 0) > 0 ORDER BY t.expiry_date, t.created_at, t.id
            """, r =>
            {
                var facts = StockLedger.MapStock(r).Facts;
                return new ReturnableBatch(facts.Id, facts.MedicineId, facts.BatchNumber, facts.ExpiryDate, facts.IneligibleReason(context.BusinessDate, context.DoNotSellThrough), r.Get<int>("available"), facts.UnitCost);
            }, ("o", context.OrganizationId), ("b", context.BranchId), ("supplier", supplierId), ("medicine", medicineId), ("through", expiresThrough), ("return", returnId ?? Guid.Empty));
    }

    public async Task<ReservationResult> ReserveAsync(
        DbTransaction transaction, StockContext context, Guid returnId, Guid supplierId, IReadOnlyList<SupplierReturnRequest> lines, bool mayOverrideFefo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        var s = DbSession.Join(transaction, cancellationToken);
        var held = await HeldAsync(s, context, returnId);

        // Every batch of the supplier with stock is locked, for the same reason as in a sale: the first ones may be empty after the wait.
        var picked = lines.Select(l => l.BatchId).OfType<Guid>().Distinct().ToArray();
        var found = await s.QueryAsync("""
            SELECT b.id, b.branch_id = @b AS here, b.supplier_id IS NOT DISTINCT FROM @supplier AS theirs, b.medicine_id
            FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            WHERE b.organization_id = @o AND (b.id = ANY(@picked) OR (b.branch_id = @b AND b.supplier_id = @supplier AND b.medicine_id = ANY(@medicines) AND l.on_hand > 0))
            """, r => (Id: r.GetGuid(0), Here: r.GetBoolean(1), Theirs: r.GetBoolean(2), Medicine: r.GetGuid(3)),
            ("o", context.OrganizationId), ("b", context.BranchId), ("supplier", supplierId), ("picked", picked), ("medicines", lines.Select(l => l.MedicineId).Distinct().ToArray()));
        var batches = found.ToDictionary(b => b.Id);
        foreach (var line in lines.Where(l => l.BatchId is not null))
        {
            var problem = !batches.TryGetValue(line.BatchId!.Value, out var batch) ? "" : !batch.Here ? "WrongBranch" : !batch.Theirs ? "WrongSupplier" : batch.Medicine != line.MedicineId ? "WrongMedicine" : null;
            if (problem is not null)
            {
                return Refused(problem.Length == 0 ? InventoryErrors.NotFound : InventoryErrors.BatchNotSellable(line.BatchId.Value, problem));
            }
        }

        var stock = await StockLedger.LockAsync(s, context, [.. found.Select(b => b.Id), .. held.Select(h => h.BatchId)]);
        held.ForEach(h => stock.Get(h.BatchId).Release(h.Quantity));
        var plan = SupplierReturnPlan.Make([.. lines.Select(l => new SupplierReturnLine(l.MedicineId, l.Quantity, l.BatchId))], [.. found.Select(b => stock.Get(b.Id))]);
        if (plan.Shortages.Count > 0)
        {
            return new ReservationResult([], [.. plan.Shortages.Select(p => new StockShortage(p.LineKey, p.MedicineId, p.Requested, p.Sellable))],
                InventoryErrors.InsufficientStock([.. plan.Shortages.Select(p => new { lineKey = p.LineKey, medicineId = p.MedicineId, requested = p.Requested, sellable = p.Sellable })]).ToFailure());
        }

        var chosenBefore = held.Where(h => h.IsManual).ToDictionary(h => h.BatchId, h => h.Quantity);
        var overrides = plan.Picks.Where(p => p.IsManual && p.Requested > chosenBefore.GetValueOrDefault(p.Batch.Facts.Id)).ToList();
        if (overrides.Count > 0 && !mayOverrideFefo)
        {
            return Refused(InventoryErrors.FefoOverrideNotPermitted);
        }

        foreach (var pick in plan.Picks)
        {
            pick.Batch.Reserve(pick.Quantity);
        }

        await StockLedger.SaveReservedAsync(s, context, stock);
        await DeleteAsync(s, context, returnId);
        await s.ExecuteAsync("""
            INSERT INTO inventory.stock_reservations (organization_id, branch_id, medicine_id, batch_id, document_type, document_id, quantity, is_manual)
            SELECT @o, @b, n.medicine, n.batch, @type, @document, n.quantity, n.manual FROM unnest(@medicines, @batches, @quantities, @manual) AS n (medicine, batch, quantity, manual)
            """, ("o", context.OrganizationId), ("b", context.BranchId), ("type", DocumentType), ("document", returnId), ("medicines", plan.Picks.Select(p => p.Batch.Facts.MedicineId).ToArray()),
            ("batches", plan.Picks.Select(p => p.Batch.Facts.Id).ToArray()), ("quantities", plan.Picks.Select(p => p.Quantity).ToArray()), ("manual", plan.Picks.Select(p => p.IsManual).ToArray()));
        foreach (var pick in overrides)
        {
            await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(context.OrganizationId, context.BranchId, context.UserId, "INVENTORY.FEFO_OVERRIDDEN", "Batch", pick.Batch.Facts.Id, null,
                JsonSerializer.Serialize(new { batchId = pick.Batch.Facts.Id, medicineId = pick.Batch.Facts.MedicineId, quantity = pick.Requested, supplierReturnId = returnId }), context.CorrelationId), s.Ct);
        }

        return new ReservationResult([.. plan.Picks.Select(p => new ReservedBatch(p.Batch.Facts.Id, p.Batch.Facts.MedicineId, p.Quantity, p.Batch.Facts.UnitCost, p.IsManual))], [], null);
    }

    public async Task ReleaseAsync(DbTransaction transaction, StockContext context, Guid returnId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var s = DbSession.Join(transaction, cancellationToken);
        var held = await HeldAsync(s, context, returnId);
        var stock = await StockLedger.LockAsync(s, context, [.. held.Select(h => h.BatchId)]);
        held.ForEach(h => stock.Get(h.BatchId).Release(h.Quantity));
        await StockLedger.SaveReservedAsync(s, context, stock);
        await DeleteAsync(s, context, returnId);
    }

    public async Task<StockFailure?> IssueAsync(DbTransaction transaction, StockContext context, Guid returnId, IReadOnlyList<BatchQuantity> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        var s = DbSession.Join(transaction, cancellationToken);
        var held = await HeldAsync(s, context, returnId);
        if (!held.Select(h => (h.BatchId, h.Quantity)).ToHashSet().SetEquals(lines.GroupBy(l => l.BatchId).Select(g => (g.Key, g.Sum(l => l.Quantity)))))
        {
            return InventoryErrors.ReservationConflict.ToFailure();
        }

        var stock = await StockLedger.LockAsync(s, context, [.. held.Select(h => h.BatchId)]);
        held.ForEach(h => stock.Get(h.BatchId).Release(h.Quantity));
        await DeleteAsync(s, context, returnId);
        return (await StockLedger.PostAsync(s, context, stock, returnId, [.. lines.Select(l => new Posting(l.BatchId, MovementType.SupplierReturn, l.Quantity, l.LineId))]))?.ToFailure();
    }

    public async Task<IReadOnlyDictionary<Guid, BatchLabel>> GetLabelsAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken)
        => (await DbSession.Join(transaction, cancellationToken).QueryAsync("SELECT id, batch_number, expiry_date FROM inventory.batches WHERE organization_id = @o AND id = ANY(@ids)",
            r => (Id: r.GetGuid(0), Label: new BatchLabel(r.GetString(1), r.GetFieldValue<DateOnly>(2))), ("o", organizationId), ("ids", batchIds.ToArray()))).ToDictionary(b => b.Id, b => b.Label);

    private static Task<List<Held>> HeldAsync(DbSession s, StockContext context, Guid returnId)
        => s.QueryAsync("SELECT batch_id, quantity, is_manual FROM inventory.stock_reservations WHERE organization_id = @o AND branch_id = @b AND document_id = @id",
            r => new Held(r.GetGuid(0), r.GetInt32(1), r.GetBoolean(2)), ("o", context.OrganizationId), ("b", context.BranchId), ("id", returnId));

    private static Task<int> DeleteAsync(DbSession s, StockContext context, Guid returnId)
        => s.ExecuteAsync("DELETE FROM inventory.stock_reservations WHERE organization_id = @o AND branch_id = @b AND document_id = @id", ("o", context.OrganizationId), ("b", context.BranchId), ("id", returnId));

    private static ReservationResult Refused(Error error) => new([], [], error.ToFailure());
}
