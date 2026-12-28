using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <param name="Number">Part of the receipt number.</param>
/// <param name="MedicineId">Receipts with a line of this medicine.</param>
/// <param name="From">First posting date (business date). Drafts have none, so a date filter leaves them out.</param>
/// <param name="InvoicingStatus">Posted receipts with this status of invoicing.</param>
public sealed record ReceiptFilter(string? Status, Guid? SupplierId, string? Number, Guid? MedicineId, DateOnly? From, DateOnly? To, int? Page, int? PageSize, string? InvoicingStatus = null, Guid? PurchaseOrderId = null);

public sealed record ReceiptListItem(
    Guid Id, string Status, string? Number, ReceiptSupplier Supplier, string? SupplierDeliveryNoteNumber, string? SupplierInvoiceReference, DateOnly SupplierDeliveryDate, DateOnly? BusinessDate, DateTimeOffset? PostedAt,
    decimal TotalNetAmount, int LineCount, DateTimeOffset CreatedAt, string? InvoicingStatus, string? PurchaseOrderNumber);

/// <summary>The goods receipts of a branch (US-05-08): drafts first, then by posting date, newest first.</summary>
public sealed class ReceiptQueries(Db db)
{
    private const string From = """
         FROM procurement.goods_receipts r JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
         WHERE r.organization_id = @o AND r.branch_id = @b
           AND (@status::text IS NULL OR r.status = @status)
           AND (@supplier::uuid IS NULL OR r.supplier_id = @supplier)
           AND (@number::text IS NULL OR position(@number IN r.number) > 0)
           AND (@from::date IS NULL OR r.business_date >= @from)
           AND (@to::date IS NULL OR r.business_date <= @to)
           AND (@order::uuid IS NULL OR r.purchase_order_id = @order)
           AND (@medicine::uuid IS NULL OR EXISTS (
               SELECT 1 FROM procurement.goods_receipt_lines l WHERE l.organization_id = @o AND l.medicine_id = @medicine AND l.goods_receipt_id = r.id))
           AND (@invoicing::text IS NULL OR (r.status = 'Posted' AND r.id IN (
               SELECT l.goods_receipt_id FROM procurement.goods_receipt_lines l WHERE l.organization_id = @o GROUP BY l.goods_receipt_id
               HAVING sum(l.paid_packs) > 0 AND @invoicing = CASE sum(l.invoiced_paid_packs) WHEN 0 THEN 'NotInvoiced' WHEN sum(l.paid_packs) THEN 'FullyInvoiced' ELSE 'PartiallyInvoiced' END)))
        """;

    public async Task<Result<Page<ReceiptListItem>>> ListAsync(Actor actor, Guid branchId, ReceiptFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new List<(string, string)>();
        if (filter.Status is not (null or "Draft" or "Posted" or "Reversed")) errors.Add(("status", "COMMON.INVALID_ENUM"));
        if (filter.InvoicingStatus is not (null or InvoicingStatus.NotInvoiced or InvoicingStatus.PartiallyInvoiced or InvoicingStatus.FullyInvoiced)) errors.Add(("invoicingStatus", "COMMON.INVALID_ENUM"));
        if (filter.From > filter.To) errors.Add(("from", "COMMON.OUT_OF_RANGE"));
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : paging.Error) is { } invalid)
        {
            return Result<Page<ReceiptListItem>>.Failure(invalid);
        }

        var number = BatchFormat.LatinDigits(filter.Number).Trim().ToUpperInvariant();
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("status", filter.Status), ("supplier", filter.SupplierId), ("number", number.Length > 0 ? number : null), ("from", filter.From), ("to", filter.To),
            ("medicine", filter.MedicineId), ("order", filter.PurchaseOrderId), ("invoicing", filter.InvoicingStatus), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
        var items = await s.QueryAsync($"""
            SELECT r.*, {ReceiptSupplier.Columns}, (SELECT count(*)::integer FROM procurement.goods_receipt_lines l WHERE l.goods_receipt_id = r.id) AS line_count,
                (SELECT p.number FROM procurement.purchase_orders p WHERE p.id = r.purchase_order_id) AS order_number,
                (SELECT sum(l.paid_packs) FROM procurement.goods_receipt_lines l WHERE l.goods_receipt_id = r.id) AS paid_packs,
                (SELECT sum(l.invoiced_paid_packs) FROM procurement.goods_receipt_lines l WHERE l.goods_receipt_id = r.id) AS invoiced_packs
            {From} ORDER BY r.business_date DESC NULLS FIRST, r.posted_at DESC, r.created_at DESC, r.id LIMIT @limit OFFSET @offset
            """, Map, parameters);
        return Result<Page<ReceiptListItem>>.Success(new Page<ReceiptListItem>(items, paging.Value.Number, paging.Value.Size, total));
    }

    private static ReceiptListItem Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number"), ReceiptSupplier.Map(r), r.Get<string>("supplier_delivery_note_number"), r.Get<string>("supplier_invoice_reference"),
        r.Get<DateOnly>("supplier_delivery_date"), r.Get<DateOnly?>("business_date"), r.Get<DateTimeOffset?>("posted_at"), r.Get<decimal>("total_net_amount"), r.Get<int>("line_count"), r.Get<DateTimeOffset>("created_at"),
        r.Get<string>("status") == "Posted" ? InvoicingStatus.Of(r.Get<long>("invoiced_packs"), r.Get<long>("paid_packs")) : null,
        r.Get<string>("order_number"));
}
