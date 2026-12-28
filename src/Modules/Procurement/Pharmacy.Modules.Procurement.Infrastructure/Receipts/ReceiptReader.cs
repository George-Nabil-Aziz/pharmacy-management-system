using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <summary>Reads one goods receipt of a branch.</summary>
public sealed class ReceiptReader(Db db, ICatalogQueries catalog)
{
    /// <summary>For reads of several statements without a lock: all of them see the same moment, so an edit in between cannot mix two versions.</summary>
    internal const string OneSnapshot = "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ";

    public Task<Result<ReceiptView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(OneSnapshot);
            return await ReadAsync(s, actor, branchId, id) is { } receipt ? Result<ReceiptView>.Success(receipt) : Result<ReceiptView>.Failure(ReceiptErrors.NotFound);
        }, ct);

    /// <summary>The receipt, or null. Works in a transaction, so that the catalog reads on the same connection.</summary>
    internal async Task<ReceiptView?> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("id", id)];
        var receipt = await s.FirstAsync(ReceiptView.Select, ReceiptView.Map, parameters);
        if (receipt is null)
        {
            return null;
        }

        var medicineIds = await s.QueryAsync("SELECT DISTINCT medicine_id FROM procurement.goods_receipt_lines WHERE organization_id = @o AND goods_receipt_id = @id", r => r.GetGuid(0), parameters);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, medicineIds, s.Transaction, s.Ct);
        return receipt with { Lines = await s.QueryAsync(ReceiptLineView.Select, r => ReceiptLineView.Map(r, medicines), parameters) };
    }

    /// <summary>
    /// Locks the receipt until the transaction ends, so that changes, posting and reversal of one receipt run one after the
    /// other, and returns it as it is then. Its purchase order is locked too: receipts of one order and changes of the order wait
    /// for each other, so its received packs and its state are true until the end. The supplier keeps its status until then. Null when the branch has no such receipt.
    /// </summary>
    internal async Task<ReceiptView?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        await s.ExecuteAsync("""
            SELECT 1 FROM procurement.goods_receipts r JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
            WHERE r.organization_id = @o AND r.branch_id = @b AND r.id = @id FOR UPDATE OF r FOR SHARE OF s
            """, ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        await s.ExecuteAsync("""
            SELECT 1 FROM procurement.purchase_orders WHERE organization_id = @o AND id = (SELECT purchase_order_id FROM procurement.goods_receipts WHERE organization_id = @o AND branch_id = @b AND id = @id) FOR UPDATE
            """, ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return await ReadAsync(s, actor, branchId, id);
    }
}
