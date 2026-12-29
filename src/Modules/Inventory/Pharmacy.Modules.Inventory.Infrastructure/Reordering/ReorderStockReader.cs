using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reordering;

public sealed class ReorderStockReader(Db db, StockContexts contexts, ReorderLevels levels) : IReorderStock
{
    public async Task<IReadOnlyList<ReorderStock>> GetAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(organizationId, branchId, Guid.Empty, "purchasing", cancellationToken);
        var own = (await levels.ReadAsync(organizationId, branchId, cancellationToken)).Values.Where(l => l.Max is not null).ToDictionary(l => l.MedicineId);
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT t.medicine_id, COALESCE(k.sellable, 0), w.since FROM unnest(@medicines) AS t (medicine_id)
            LEFT JOIN (SELECT b.medicine_id, sum(l.on_hand - l.reserved) AS sellable
                       FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
                       WHERE b.organization_id = @o AND b.branch_id = @b AND b.medicine_id = ANY(@medicines) AND {InventoryAllocation.IsSellable} GROUP BY b.medicine_id) k ON k.medicine_id = t.medicine_id
            LEFT JOIN inventory.low_stock w ON w.organization_id = @o AND w.branch_id = @b AND w.medicine_id = t.medicine_id
            """, r => new ReorderStock(r.GetGuid(0), own[r.GetGuid(0)].Min, own[r.GetGuid(0)].Max!.Value, r.GetInt64(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2)),
            ("medicines", own.Keys.ToArray()), ("o", organizationId), ("b", branchId), ("through", context.DoNotSellThrough));
    }
}
