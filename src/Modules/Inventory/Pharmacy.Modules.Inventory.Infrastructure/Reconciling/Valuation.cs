using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reconciling;

/// <summary>What the stock was worth, computed from the ledger (US-04-26).</summary>
public sealed class Valuation(Db db, ISettingsReader settings) : IInventoryValuation
{
    public async Task<IReadOnlyList<MedicineValuation>> GetAsOfAsync(Guid organizationId, Guid branchId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT medicine_id, sum(quantity)::bigint, sum(round(quantity * unit_cost, 2)) FROM (
                SELECT medicine_id, batch_id, unit_cost, sum(quantity_delta) AS quantity FROM inventory.stock_movements
                WHERE organization_id = @o AND branch_id = @b AND occurred_at <= @at GROUP BY medicine_id, batch_id, unit_cost) batches
            WHERE quantity <> 0 GROUP BY medicine_id
            """, r => new MedicineValuation(r.GetGuid(0), r.GetInt64(1), r.GetDecimal(2)), ("o", organizationId), ("b", branchId), ("at", asOf.UtcDateTime));
    }

    public async Task<IReadOnlyList<ValuationSnapshot>> GetSnapshotsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT business_date, medicine_id, sellable_qty, sellable_value, near_expiry_qty, near_expiry_value, expired_qty, expired_value, quarantined_qty, quarantined_value
            FROM inventory.valuation_snapshots WHERE organization_id = @o AND branch_id = @b AND business_date BETWEEN @from AND @to ORDER BY business_date, medicine_id
            """, r => new ValuationSnapshot(r.GetFieldValue<DateOnly>(0), r.GetGuid(1), r.GetInt32(2), r.GetDecimal(3), r.GetInt32(4), r.GetDecimal(5), r.GetInt32(6), r.GetDecimal(7), r.GetInt32(8), r.GetDecimal(9)),
            ("o", organizationId), ("b", branchId), ("from", from), ("to", to));
    }

    /// <summary>
    /// Values every business date since the last snapshot up to yesterday, so days without the server are made up for. The
    /// ledger is never dated back, so a date gives the same result whenever it is computed. The first run starts with yesterday.
    /// </summary>
    internal async Task TakeSnapshotsAsync(StockContext context, CancellationToken ct)
    {
        var yesterday = context.BusinessDate.AddDays(-1);
        var nearDays = await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, context.OrganizationId, context.BranchId, ct);
        await using var s = await db.OpenAsync(ct);
        (string, object?)[] branch = [("o", context.OrganizationId), ("b", context.BranchId)];
        var last = await s.ScalarAsync<DateOnly?>("SELECT max(business_date) FROM inventory.valuation_snapshots WHERE organization_id = @o AND branch_id = @b", branch);
        for (var date = last?.AddDays(1) ?? yesterday; date <= yesterday; date = date.AddDays(1))
        {
            // The quarantine workflow is not built yet; a batch counts as quarantined when it is now (US-04-17).
            await s.ExecuteAsync("""
                INSERT INTO inventory.valuation_snapshots (organization_id, branch_id, business_date, medicine_id, sellable_qty, sellable_value, near_expiry_qty, near_expiry_value, expired_qty, expired_value, quarantined_qty, quarantined_value)
                SELECT @o, @b, @date, medicine_id,
                    COALESCE(sum(quantity) FILTER (WHERE bucket = 'S'), 0), COALESCE(sum(value) FILTER (WHERE bucket = 'S'), 0), COALESCE(sum(quantity) FILTER (WHERE bucket = 'N'), 0), COALESCE(sum(value) FILTER (WHERE bucket = 'N'), 0),
                    COALESCE(sum(quantity) FILTER (WHERE bucket = 'E'), 0), COALESCE(sum(value) FILTER (WHERE bucket = 'E'), 0), COALESCE(sum(quantity) FILTER (WHERE bucket = 'Q'), 0), COALESCE(sum(value) FILTER (WHERE bucket = 'Q'), 0)
                FROM (
                    SELECT b.medicine_id, m.quantity, round(m.quantity * b.unit_cost, 2) AS value,
                        CASE WHEN b.quarantined_at IS NOT NULL THEN 'Q' WHEN b.expiry_date <= @date THEN 'E' WHEN b.expiry_date <= @near THEN 'N' ELSE 'S' END AS bucket
                    FROM (SELECT batch_id, sum(quantity_delta) AS quantity FROM inventory.stock_movements WHERE organization_id = @o AND branch_id = @b AND business_date <= @date GROUP BY batch_id) m
                    JOIN inventory.batches b ON b.id = m.batch_id WHERE m.quantity <> 0) batches
                GROUP BY medicine_id ORDER BY medicine_id ON CONFLICT DO NOTHING
                """, [.. branch, ("date", date), ("near", date.AddDays(nearDays))]);
        }
    }
}
