using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <summary>What makes two arrivals the same batch (BR-04-004). The batch number is normalized.</summary>
public sealed record BatchKey(Guid MedicineId, string BatchNumber, DateOnly ExpiryDate, decimal UnitCost, Guid? SupplierId);

/// <summary>Finds or creates the batches of stock that arrives.</summary>
internal static class InboundBatches
{
    /// <summary>
    /// The batch of every key. The medicines must be locked (<c>IMedicineLocks</c>): that lets only one transaction at a time
    /// add batches of a medicine, so neither a duplicate batch nor two expiry dates for one number can slip in.
    /// </summary>
    /// <param name="prices">Selling price override for the batches that are created.</param>
    /// <param name="allowOtherExpiry">True only when a wrong expiry date is being corrected.</param>
    public static async Task<Result<IReadOnlyDictionary<BatchKey, Guid>>> FindOrCreateAsync(
        DbSession s, StockContext context, IReadOnlyCollection<BatchKey> keys, IReadOnlyDictionary<BatchKey, decimal>? prices = null, bool allowOtherExpiry = false)
    {
        var wanted = keys.Distinct().ToList();
        var batches = (await s.QueryAsync("""
            SELECT id, medicine_id, batch_number, expiry_date, unit_cost, supplier_id FROM inventory.batches
            WHERE organization_id = @o AND branch_id = @b AND medicine_id = ANY(@medicines) AND batch_number = ANY(@numbers)
            """, r => (Id: r.GetGuid(0), Key: new BatchKey(r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.Get<Guid?>("supplier_id"))),
            ("o", context.OrganizationId), ("b", context.BranchId), ("medicines", wanted.Select(k => k.MedicineId).Distinct().ToArray()), ("numbers", wanted.Select(k => k.BatchNumber).Distinct().ToArray())))
            .ToDictionary(b => b.Key, b => b.Id);

        if (!allowOtherExpiry && ExpiryMismatch(batches.Keys, wanted) is { } mismatch)
        {
            return Result<IReadOnlyDictionary<BatchKey, Guid>>.Failure(mismatch);
        }

        var created = wanted.Where(k => !batches.ContainsKey(k)).ToList();
        if (created.Count > 0)
        {
            var ids = created.Select(_ => Guid.CreateVersion7()).ToArray();
            await s.ExecuteAsync("""
                INSERT INTO inventory.batches (id, organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, supplier_id, selling_price_override, status, created_at, created_by)
                SELECT n.id, @o, @b, n.medicine, n.number, n.expiry, n.cost, n.supplier, n.price, 'Depleted', @at, @u
                FROM unnest(@ids, @medicines, @numbers, @expiries, @costs, @suppliers, @prices) AS n (id, medicine, number, expiry, cost, supplier, price)
                """, ("o", context.OrganizationId), ("b", context.BranchId), ("at", context.At.UtcDateTime), ("u", context.UserId), ("ids", ids),
                ("medicines", created.Select(k => k.MedicineId).ToArray()), ("numbers", created.Select(k => k.BatchNumber).ToArray()), ("expiries", created.Select(k => k.ExpiryDate).ToArray()),
                ("costs", created.Select(k => k.UnitCost).ToArray()), ("suppliers", created.Select(k => k.SupplierId).ToArray()),
                ("prices", created.Select(k => prices is not null && prices.TryGetValue(k, out var price) ? price : (decimal?)null).ToArray()));
            await StockLedger.OpenBalancesAsync(s, context, ids);
            for (var i = 0; i < ids.Length; i++)
            {
                batches.Add(created[i], ids[i]);
            }
        }

        return Result<IReadOnlyDictionary<BatchKey, Guid>>.Success(batches);
    }

    /// <summary>
    /// One printed number has one expiry date (VR-04-006), so a second date is a typing mistake. A number that already has the
    /// wanted date is fine: the other batch is then the corrected mistake.
    /// </summary>
    private static Error? ExpiryMismatch(IEnumerable<BatchKey> existing, IReadOnlyList<BatchKey> wanted)
    {
        var known = existing.ToLookup(k => (k.MedicineId, k.BatchNumber), k => k.ExpiryDate);
        var requested = wanted.ToLookup(k => (k.MedicineId, k.BatchNumber), k => k.ExpiryDate);
        foreach (var key in wanted)
        {
            var dates = known[(key.MedicineId, key.BatchNumber)].ToList();
            if (!dates.Contains(key.ExpiryDate) && dates.Concat(requested[(key.MedicineId, key.BatchNumber)]).FirstOrDefault(d => d != key.ExpiryDate) is var other && other != default)
            {
                return InventoryErrors.ExpiryMismatch(key.MedicineId, key.BatchNumber, other);
            }
        }

        return null;
    }
}
