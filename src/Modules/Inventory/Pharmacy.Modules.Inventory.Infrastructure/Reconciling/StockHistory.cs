using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Reordering;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reconciling;

/// <summary>Reads the ledger by business date for reports (US-09-02, US-09-09, US-09-11, US-09-20).</summary>
public sealed class StockHistory(Db db, StockContexts contexts, ReorderLevels levels) : IStockHistory
{
    private const string InScope = "m.organization_id = @o AND m.branch_id = @b AND m.business_date BETWEEN @from AND @to";

    public async Task<IReadOnlyList<MovementDay>> GetDaysAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT m.business_date, m.type, sum(m.quantity_delta)::bigint, sum(round(m.quantity_delta * m.unit_cost, 2)) FROM inventory.stock_movements m WHERE {InScope} GROUP BY m.business_date, m.type ORDER BY m.business_date, m.type
            """, r => new MovementDay(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetInt64(2), r.GetDecimal(3)), ("o", organizationId), ("b", branchId), ("from", from), ("to", to));
    }

    public async Task<IReadOnlyList<StockMovementItem>> GetMovementsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, IReadOnlyCollection<string> types, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(types);
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT m.business_date, m.type, m.medicine_id, m.batch_id, b.batch_number, m.quantity_delta, m.unit_cost, round(m.quantity_delta * m.unit_cost, 2), m.source_document_type, m.source_document_id, COALESCE(d.number, t.number)
            FROM inventory.stock_movements m JOIN inventory.batches b ON b.organization_id = m.organization_id AND b.id = m.batch_id
                LEFT JOIN inventory.stock_documents d ON d.organization_id = m.organization_id AND d.id = m.source_document_id
                LEFT JOIN inventory.stocktakes t ON t.organization_id = m.organization_id AND t.id = m.source_document_id
            WHERE {InScope} AND m.type = ANY(@types) ORDER BY m.position
            """, r => new StockMovementItem(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetGuid(2), r.GetGuid(3), r.GetString(4), r.GetInt32(5), r.GetDecimal(6), r.GetDecimal(7), r.GetString(8), r.GetGuid(9), r.IsDBNull(10) ? null : r.GetString(10)),
            ("o", organizationId), ("b", branchId), ("from", from), ("to", to), ("types", types.ToArray()));
    }

    public async Task<IReadOnlyList<BatchOnHand>> GetAsOfAsync(Guid organizationId, Guid branchId, DateOnly date, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT b.id, b.medicine_id, b.batch_number, b.expiry_date, CASE WHEN b.expiry_date <= @date THEN 'Expired' ELSE 'Sellable' END, m.quantity, b.unit_cost, round(m.quantity * b.unit_cost, 2), b.selling_price_override
            FROM (SELECT batch_id, sum(quantity_delta)::integer AS quantity FROM inventory.stock_movements WHERE organization_id = @o AND branch_id = @b AND business_date <= @date GROUP BY batch_id) m
                JOIN inventory.batches b ON b.organization_id = @o AND b.id = m.batch_id
            WHERE m.quantity <> 0 ORDER BY b.expiry_date, b.created_at, b.id
            """, r => new BatchOnHand(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetString(4), r.GetInt32(5), 0, r.GetDecimal(6), r.GetDecimal(7), r.IsDBNull(8) ? null : r.GetDecimal(8)),
            ("o", organizationId), ("b", branchId), ("date", date));
    }

    public async Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, string timeZone, DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("SELECT DISTINCT business_date FROM inventory.stock_movements WHERE organization_id = @o AND branch_id = @b AND business_date >= (@since AT TIME ZONE @tz)::date AND occurred_at >= @since",
            r => r.GetFieldValue<DateOnly>(0), ("o", organizationId), ("b", branchId), ("tz", timeZone), ("since", since.UtcDateTime));
    }

    public async Task<int> CountLowStockAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(organizationId, branchId, Guid.Empty, "report", cancellationToken);
        var current = await levels.ReadAsync(organizationId, branchId, cancellationToken);
        await using var s = await db.OpenAsync(cancellationToken);
        return (await ReorderLevels.FindLowAsync(s, context, current)).Count;
    }
}
