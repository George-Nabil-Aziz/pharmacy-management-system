using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <param name="Sellable">Base units, as <paramref name="OnOrder"/>, <paramref name="MinQuantity"/> and <paramref name="MaxQuantity"/>.</param>
/// <param name="OnOrder">Not received yet of approved orders.</param>
/// <param name="WaitingPacks">In orders that nobody has approved yet. They are not counted as on order, but somebody has thought of them.</param>
/// <param name="Supplier">Who delivered the medicine to this branch last; null when nobody did.</param>
/// <param name="LowSince">Set while the medicine is also on the list of low stock.</param>
public sealed record PurchaseSuggestionView(
    ReceiptMedicine Medicine, long Sellable, long OnOrder, int MinQuantity, int MaxQuantity, int SuggestedPacks, int WaitingPacks, ReceiptSupplier? Supplier, DateTimeOffset? LowSince)
{
    /// <summary>What a pack cost last time. Left out without <c>catalog.costs.read</c>, and when it is not known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LastUnitCostPerPack { get; init; }
}

public sealed record PurchaseSuggestionList(IReadOnlyList<PurchaseSuggestionView> Items);

/// <summary>What a branch should order, from its reorder levels, its stock and its open orders (US-05-22).</summary>
public sealed class PurchaseSuggestions(Db db, IReorderStock stock, ICatalogQueries catalog)
{
    public async Task<Result<PurchaseSuggestionList>> ListAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var levels = await stock.GetAsync(actor.OrganizationId, branchId, ct);
        var ids = levels.Select(l => l.MedicineId).ToArray();
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, ids, null, ct);
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("medicines", ids)];
        await using var s = await db.OpenAsync(ct);
        var ordered = (await s.QueryAsync("""
            SELECT l.medicine_id,
                   COALESCE(sum(GREATEST(l.ordered_packs - l.received_paid_packs, 0)::bigint * l.pack_size) FILTER (WHERE p.status IN ('Approved', 'PartiallyReceived')), 0)::bigint,
                   COALESCE(sum(l.ordered_packs) FILTER (WHERE p.status IN ('Draft', 'Submitted')), 0)::integer
            FROM procurement.purchase_orders p JOIN procurement.purchase_order_lines l ON l.organization_id = p.organization_id AND l.purchase_order_id = p.id
            WHERE p.organization_id = @o AND p.branch_id = @b AND p.status IN ('Draft', 'Submitted', 'Approved', 'PartiallyReceived') AND l.medicine_id = ANY(@medicines)
            GROUP BY l.medicine_id
            """, r => (Id: r.GetGuid(0), OnOrder: r.GetInt64(1), Waiting: r.GetInt32(2)), parameters)).ToDictionary(o => o.Id);
        var suppliers = (await s.QueryAsync($"""
            SELECT DISTINCT ON (l.medicine_id) l.medicine_id, {ReceiptSupplier.Columns}
            FROM procurement.goods_receipt_lines l
            JOIN procurement.goods_receipts r ON r.organization_id = l.organization_id AND r.id = l.goods_receipt_id
            JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
            WHERE l.organization_id = @o AND r.branch_id = @b AND r.status = 'Posted' AND l.medicine_id = ANY(@medicines)
            ORDER BY l.medicine_id, r.posted_at DESC, r.id DESC
            """, r => (Id: r.GetGuid(0), Supplier: ReceiptSupplier.Map(r)), parameters)).ToDictionary(x => x.Id, x => x.Supplier);

        var items = new List<PurchaseSuggestionView>();
        foreach (var level in levels)
        {
            var medicine = medicines[level.MedicineId];
            var (_, onOrder, waiting) = ordered.GetValueOrDefault(level.MedicineId);
            if (PurchaseSuggestion.Packs(level.Min, level.Max, level.Sellable, onOrder, medicine.PackSize) is { } packs)
            {
                items.Add(new PurchaseSuggestionView(ReceiptMedicine.Of(medicine), level.Sellable, onOrder, level.Min, level.Max, packs, waiting, suppliers.GetValueOrDefault(level.MedicineId), level.LowSince)
                {
                    LastUnitCostPerPack = actor.Can("catalog.costs.read") ? medicine.LastPurchaseCost * medicine.PackSize : null,
                });
            }
        }

        return Result<PurchaseSuggestionList>.Success(new PurchaseSuggestionList(
            [.. items.OrderBy(i => i.Supplier is null).ThenBy(i => i.Supplier?.Code, StringComparer.Ordinal).ThenBy(i => i.Medicine.TradeNameEn, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Medicine.Id)]));
    }
}
