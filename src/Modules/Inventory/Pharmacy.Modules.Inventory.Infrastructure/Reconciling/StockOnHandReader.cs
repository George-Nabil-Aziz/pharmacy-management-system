using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reconciling;

/// <summary>The balances of the batches with their class and value, for reports (US-09-08, US-09-10).</summary>
public sealed class StockOnHandReader(Db db, StockContexts contexts) : IStockOnHand
{
    public async Task<IReadOnlyList<BatchOnHand>> GetAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(organizationId, branchId, Guid.Empty, "report", cancellationToken);
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT b.id, b.medicine_id, b.batch_number, b.expiry_date, b.unit_cost, b.selling_price_override, b.quarantined_at IS NOT NULL AS quarantined, b.created_at, l.on_hand, l.reserved
            FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            WHERE b.organization_id = @o AND b.branch_id = @b AND l.on_hand > 0 ORDER BY b.expiry_date, b.created_at, b.id
            """, r =>
        {
            var facts = new BatchFacts(r.Get<Guid>("id"), r.Get<Guid>("medicine_id"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"), r.Get<decimal>("unit_cost"),
                r.Get<decimal?>("selling_price_override"), r.Get<bool>("quarantined"), r.Get<DateTimeOffset>("created_at"));
            var onHand = r.Get<int>("on_hand");
            return new BatchOnHand(facts.Id, facts.MedicineId, facts.BatchNumber, facts.ExpiryDate, facts.IneligibleReason(context.BusinessDate, context.DoNotSellThrough) ?? "Sellable", onHand,
                r.Get<int>("reserved"), facts.UnitCost, Money.Of(onHand * facts.UnitCost).RoundToDocument().Amount, facts.SellingPriceOverride);
        }, ("o", organizationId), ("b", branchId));
    }
}
