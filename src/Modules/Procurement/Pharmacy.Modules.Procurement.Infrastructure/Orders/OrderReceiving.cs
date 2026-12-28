using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <summary>What a goods receipt and its purchase order have to do with each other (US-05-12, US-05-07-AC4).</summary>
internal static class OrderReceiving
{
    /// <summary>Goods may be received for an order in this state.</summary>
    public static bool IsOpen(string status) => status is "Approved" or "PartiallyReceived";

    /// <summary>
    /// Whether the draft may be saved for its order. The order of a saved draft may have been closed since: the draft can
    /// still be corrected, and posting it is refused (SPEC-05 E-08).
    /// </summary>
    public static async Task<Error?> CheckDraftAsync(DbSession s, Actor actor, Guid branchId, ReceiptDraft draft, Guid? savedOrderId)
    {
        if (draft.PurchaseOrderId is not { } id)
        {
            return null;
        }

        var order = await s.FirstAsync("SELECT branch_id, supplier_id, status FROM procurement.purchase_orders WHERE organization_id = @o AND id = @id",
            r => new { BranchId = r.GetGuid(0), SupplierId = r.GetGuid(1), Status = r.GetString(2) }, ("o", actor.OrganizationId), ("id", id));
        if ((order is null ? PurchaseOrderErrors.NotFound
            : order.BranchId != branchId || order.SupplierId != draft.SupplierId ? PurchaseOrderErrors.Mismatch
            : id != savedOrderId && !IsOpen(order.Status) ? PurchaseOrderErrors.NotReceivable : null) is { } refused)
        {
            return refused;
        }

        // An order has one line for a medicine, so the medicine tells which line is received.
        var ordered = await s.QueryAsync("SELECT medicine_id FROM procurement.purchase_order_lines WHERE organization_id = @o AND purchase_order_id = @id", r => r.GetGuid(0), ("o", actor.OrganizationId), ("id", id));
        return ReceiptErrors.Combine([.. draft.Lines.Index().Where(l => !ordered.Contains(l.Item.MedicineId)).Select(l => ($"lines[{l.Index}].medicineId", PurchaseOrderErrors.LineMismatch))]);
    }

    /// <summary>What the order allows to receive, for a receipt that was read while the order was locked. Bonus packs do not count (BR-05-014).</summary>
    public static Error? CheckPosting(ReceiptView receipt, decimal tolerancePercent)
    {
        if (receipt.PurchaseOrder is not { } order)
        {
            return null;
        }

        if (!IsOpen(order.Status))
        {
            return PurchaseOrderErrors.NotReceivable;
        }

        var tooMany = receipt.Lines.GroupBy(l => l.OrderLine!.Id).Where(g =>
        {
            var (paid, ordered) = (g.Sum(l => l.PaidPacks), g.First().OrderLine!);
            return paid > 0 && ordered.ReceivedPacks + paid > OrderRules.MostPacks(ordered.OrderedPacks, tolerancePercent);
        }).Select(g => g.Key).ToHashSet();
        return ReceiptErrors.Combine([.. receipt.Lines.Index().Where(l => tooMany.Contains(l.Item.OrderLine!.Id)).Select(l => ($"lines[{l.Index}].paidPacks", PurchaseOrderErrors.OverReceipt))]);
    }

    /// <summary>
    /// Counts the packs of a posted receipt in its order, or takes those of a reversed one back, and derives the state of the
    /// order (FR-05-035). A closed order stays closed. <see cref="ReceiptReader.LockAsync"/> has locked the order.
    /// </summary>
    public static async Task CountAsync(DbSession s, Actor actor, ReceiptView receipt, bool reversed, DateTimeOffset at)
    {
        if (receipt.PurchaseOrder is not { } order)
        {
            return;
        }

        await s.ExecuteAsync("""
            UPDATE procurement.purchase_order_lines p SET received_paid_packs = p.received_paid_packs + @sign * r.paid, received_bonus_packs = p.received_bonus_packs + @sign * r.bonus
            FROM (SELECT purchase_order_line_id AS id, sum(paid_packs)::integer AS paid, sum(bonus_packs)::integer AS bonus
                  FROM procurement.goods_receipt_lines WHERE organization_id = @o AND goods_receipt_id = @receipt GROUP BY purchase_order_line_id) r
            WHERE p.organization_id = @o AND p.id = r.id
            """, ("sign", reversed ? -1 : 1), ("o", actor.OrganizationId), ("receipt", receipt.Id));
        await s.ExecuteAsync("""
            UPDATE procurement.purchase_orders p SET updated_at = @at, updated_by = @u, status = CASE WHEN p.status = 'Closed' THEN 'Closed' ELSE (
                SELECT CASE WHEN bool_and(l.received_paid_packs >= l.ordered_packs) THEN 'Received' WHEN bool_or(l.received_paid_packs + l.received_bonus_packs > 0) THEN 'PartiallyReceived' ELSE 'Approved' END
                FROM procurement.purchase_order_lines l WHERE l.organization_id = p.organization_id AND l.purchase_order_id = p.id) END
            WHERE p.organization_id = @o AND p.id = @id
            """, ("at", at), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", order.Id));
    }
}
