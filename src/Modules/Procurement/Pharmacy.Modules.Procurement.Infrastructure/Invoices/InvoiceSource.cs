using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>What a posted receipt line says about an invoice line.</summary>
/// <param name="OrderCostPerPack">Expected cost of the purchase order line; null without one.</param>
internal sealed record InvoiceSource(Guid ReceiptLineId, Guid MedicineId, int RemainingPacks, decimal ReceiptCostPerPack, decimal ReceiptDiscountPercent, decimal? OrderCostPerPack)
{
    /// <summary>
    /// The lines that belong to posted receipts of the supplier in the branch. Their receipts stay as they are until the
    /// transaction ends: a reversal waits and then finds the invoice, or it was first and the lines are missing here (FR-05-023).
    /// </summary>
    /// <param name="toInvoice">Also locks the lines, because their invoiced packs are going to change.</param>
    public static async Task<IReadOnlyDictionary<Guid, InvoiceSource>> LockAsync(DbSession s, Guid organizationId, Guid branchId, Guid supplierId, IEnumerable<Guid> receiptLineIds, bool toInvoice)
    {
        (string, object?)[] parameters = [("o", organizationId), ("b", branchId), ("supplier", supplierId), ("ids", receiptLineIds.ToArray())];
        await s.ExecuteAsync("""
            SELECT 1 FROM procurement.goods_receipts r
            WHERE r.organization_id = @o AND r.branch_id = @b AND r.id IN (SELECT l.goods_receipt_id FROM procurement.goods_receipt_lines l WHERE l.organization_id = @o AND l.id = ANY(@ids))
            ORDER BY r.id FOR SHARE
            """, parameters);
        if (toInvoice)
        {
            await LockLinesAsync(s, organizationId, receiptLineIds);
        }

        return (await s.QueryAsync("""
            SELECT l.id, l.medicine_id, l.paid_packs - l.invoiced_paid_packs AS remaining, l.unit_cost_per_pack, l.discount_percent, p.expected_unit_cost_per_pack AS order_cost
            FROM procurement.goods_receipt_lines l JOIN procurement.goods_receipts r ON r.organization_id = l.organization_id AND r.id = l.goods_receipt_id
                LEFT JOIN procurement.purchase_order_lines p ON p.organization_id = l.organization_id AND p.id = l.purchase_order_line_id
            WHERE l.organization_id = @o AND l.id = ANY(@ids) AND r.branch_id = @b AND r.supplier_id = @supplier AND r.status = 'Posted'
            """, r => new InvoiceSource(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetDecimal(3), r.GetDecimal(4), r.Get<decimal?>("order_cost")), parameters)).ToDictionary(l => l.ReceiptLineId);
    }

    /// <summary>Adds the packs of the lines of an invoice to what is invoiced, or takes them away (<paramref name="sign"/> -1). The lines must be locked.</summary>
    public static Task<int> MovePacksAsync(DbSession s, Guid organizationId, Guid invoiceId, int sign)
        => s.ExecuteAsync("""
            UPDATE procurement.goods_receipt_lines l SET invoiced_paid_packs = l.invoiced_paid_packs + @sign * i.invoiced_packs
            FROM procurement.supplier_invoice_lines i
            WHERE i.organization_id = @o AND i.supplier_invoice_id = @invoice AND l.organization_id = @o AND l.id = i.goods_receipt_line_id
            """, ("sign", sign), ("o", organizationId), ("invoice", invoiceId));

    /// <summary>In the order of their ids, so that two invoices never wait for each other.</summary>
    public static Task<int> LockLinesAsync(DbSession s, Guid organizationId, IEnumerable<Guid> receiptLineIds)
        => s.ExecuteAsync("SELECT 1 FROM procurement.goods_receipt_lines WHERE organization_id = @o AND id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE", ("o", organizationId), ("ids", receiptLineIds.ToArray()));

    /// <summary>Whether an invoice that is not cancelled has a line of this receipt; a draft counts too (FR-05-023). Lock the receipt before.</summary>
    public static Task<bool> IsInvoicedAsync(DbSession s, Guid organizationId, Guid receiptId)
        => s.ScalarAsync<bool>("""
            SELECT EXISTS (
                SELECT 1 FROM procurement.goods_receipt_lines l
                JOIN procurement.supplier_invoice_lines i ON i.organization_id = l.organization_id AND i.goods_receipt_line_id = l.id
                JOIN procurement.supplier_invoices v ON v.organization_id = i.organization_id AND v.id = i.supplier_invoice_id
                WHERE l.organization_id = @o AND l.goods_receipt_id = @receipt AND v.status <> 'Cancelled')
            """, ("o", organizationId), ("receipt", receiptId));
}
