using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reordering;

/// <param name="Max">Null when the level is the default of the catalog, which has no maximum.</param>
public sealed record ReorderLevel(Guid MedicineId, int Min, int? Max);

public sealed record LowStock(ReorderLevel Level, long Sellable);

/// <summary>Which medicines of a branch are below their reorder level.</summary>
public sealed class ReorderLevels(Db db, ICatalogQueries catalog)
{
    /// <summary>
    /// The setting of the branch, or else the default minimum of the medicine (FR-03-011). Deactivated medicines have no level,
    /// because nobody orders them; their settings count again when they are reactivated (FR-04-046).
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, ReorderLevel>> ReadAsync(Guid organizationId, Guid branchId, CancellationToken ct)
    {
        var defaults = await catalog.GetDefaultMinStocksAsync(organizationId, ct);
        var inactive = await catalog.GetInactiveIdsAsync(organizationId, ct);
        await using var s = await db.OpenAsync(ct);
        var settings = await s.QueryAsync("SELECT medicine_id, min_quantity, max_quantity, is_active FROM inventory.reorder_settings WHERE organization_id = @o AND branch_id = @b",
            r => (Level: new ReorderLevel(r.GetGuid(0), r.GetInt32(1), r.GetInt32(2)), Active: r.GetBoolean(3)), ("o", organizationId), ("b", branchId));
        var own = settings.Select(x => x.Level.MedicineId).ToHashSet();
        return settings.Where(x => x.Active && !inactive.Contains(x.Level.MedicineId)).Select(x => x.Level)
            .Concat(defaults.Where(d => !own.Contains(d.Key)).Select(d => new ReorderLevel(d.Key, d.Value, null))).ToDictionary(l => l.MedicineId);
    }

    /// <summary>
    /// The medicines whose sellable stock is below the minimum. A default of the catalog counts only when the branch has ever
    /// had the medicine; otherwise everything a pharmacy does not sell would be low.
    /// </summary>
    internal static async Task<List<LowStock>> FindLowAsync(DbSession s, StockContext context, IReadOnlyDictionary<Guid, ReorderLevel> levels)
        => await s.QueryAsync($"""
            SELECT t.medicine_id, COALESCE(k.sellable, 0) FROM unnest(@medicines, @minimums, @own) AS t (medicine_id, minimum, own)
            LEFT JOIN (SELECT b.medicine_id, sum(CASE WHEN {InventoryAllocation.IsSellable} THEN l.on_hand - l.reserved ELSE 0 END) AS sellable
                       FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id WHERE b.organization_id = @o AND b.branch_id = @b GROUP BY b.medicine_id) k ON k.medicine_id = t.medicine_id
            WHERE COALESCE(k.sellable, 0) < t.minimum AND (t.own OR k.medicine_id IS NOT NULL)
            """, r => new LowStock(levels[r.GetGuid(0)], r.GetInt64(1)), ("medicines", levels.Keys.ToArray()), ("minimums", levels.Values.Select(l => l.Min).ToArray()), ("own", levels.Values.Select(l => l.Max is not null).ToArray()),
            ("o", context.OrganizationId), ("b", context.BranchId), ("through", context.DoNotSellThrough));
}
