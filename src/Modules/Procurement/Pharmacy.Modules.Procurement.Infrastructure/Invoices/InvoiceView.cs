using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>A line with its amounts and the received line it belongs to.</summary>
/// <param name="RemainingPacks">Paid packs of the receipt line that no posted invoice contains now.</param>
/// <param name="TaxRate">Percentage of the tax category when the line was saved.</param>
/// <param name="PriceVariancePercent">Found when the draft was saved, and again by the posting.</param>
/// <param name="Difference">Why the line is flagged: <c>Price</c>, <c>Discount</c> or <c>Both</c>.</param>
public sealed record InvoiceLineView(
    Guid Id, Guid GoodsReceiptLineId, Guid ReceiptId, string ReceiptNumber, DateOnly ReceiptDate, ReceiptMedicine Medicine, string BatchNumber, int PaidPacks, int RemainingPacks, int InvoicedPacks,
    decimal UnitCostPerPack, decimal DiscountPercent, decimal NetAmount, decimal TaxRate, decimal TaxAmount, decimal ReceiptUnitCostPerPack, decimal ReceiptDiscountPercent, decimal? PoUnitCostPerPack,
    decimal? PriceVariancePercent, bool IsFlagged, string? Difference)
{
    internal const string Select = """
        SELECT i.*, r.id AS receipt_id, r.number AS receipt_number, r.business_date AS receipt_date, l.batch_number, l.paid_packs, l.paid_packs - l.invoiced_paid_packs AS remaining_packs,
            l.discount_percent AS receipt_discount_percent
        FROM procurement.supplier_invoice_lines i
        JOIN procurement.goods_receipt_lines l ON l.organization_id = i.organization_id AND l.id = i.goods_receipt_line_id
        JOIN procurement.goods_receipts r ON r.organization_id = l.organization_id AND r.id = l.goods_receipt_id
        WHERE i.organization_id = @o AND i.supplier_invoice_id = @id ORDER BY i.line_no
        """;

    internal static InvoiceLineView Map(NpgsqlDataReader r, IReadOnlyDictionary<Guid, CatalogMedicine> medicines) => new(
        r.Get<Guid>("id"), r.Get<Guid>("goods_receipt_line_id"), r.Get<Guid>("receipt_id"), r.Get<string>("receipt_number")!, r.Get<DateOnly>("receipt_date"), ReceiptMedicine.Of(medicines[r.Get<Guid>("medicine_id")]),
        r.Get<string>("batch_number")!, r.Get<int>("paid_packs"), r.Get<int>("remaining_packs"), r.Get<int>("invoiced_packs"), r.Get<decimal>("unit_cost_per_pack"), r.Get<decimal>("discount_percent"),
        r.Get<decimal>("net_amount"), r.Get<decimal>("tax_rate"), r.Get<decimal>("tax_amount"), r.Get<decimal>("receipt_unit_cost_per_pack"), r.Get<decimal>("receipt_discount_percent"),
        r.Get<decimal?>("po_unit_cost_per_pack"), r.Get<decimal?>("price_variance_percent"), r.Get<bool>("is_flagged"), r.Get<string>("difference"));
}

/// <summary>A supplier invoice with its lines. <see cref="Etag"/> is part of the body because the answer to a posting is stored and replayed.</summary>
/// <param name="SubtotalNet">Sum of the lines, before the discount of the invoice.</param>
public sealed record InvoiceView(
    Guid Id, string Status, string? Number, ReceiptSupplier Supplier, string SupplierInvoiceNumber, DateOnly InvoiceDate, DateOnly DueDate, string? Notes, decimal SubtotalNet, decimal HeaderDiscountAmount,
    decimal TaxAmount, decimal TotalAmount, decimal SupplierStatedTotal, decimal PaidAmount, decimal OutstandingAmount, bool HasVariance, string? VarianceReason, Guid? VarianceApprovedBy, DateOnly? BusinessDate,
    DateTimeOffset? PostedAt, Guid? PostedBy, DateTimeOffset? CancelledAt, Guid? CancelledBy, string? CancellationReason, DateTimeOffset CreatedAt, Guid CreatedBy, DateTimeOffset UpdatedAt, string Etag,
    IReadOnlyList<InvoiceLineView> Lines)
{
    internal const string Select = $"""
        SELECT v.*, v.xmin::text AS etag, {ReceiptSupplier.Columns}
        FROM procurement.supplier_invoices v JOIN procurement.suppliers s ON s.organization_id = v.organization_id AND s.id = v.supplier_id
        WHERE v.organization_id = @o AND v.branch_id = @b AND v.id = @id
        """;

    internal static InvoiceView Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number"), ReceiptSupplier.Map(r), r.Get<string>("supplier_invoice_number")!, r.Get<DateOnly>("invoice_date"), r.Get<DateOnly>("due_date"),
        r.Get<string>("notes"), r.Get<decimal>("subtotal_net"), r.Get<decimal>("header_discount_amount"), r.Get<decimal>("tax_amount"), r.Get<decimal>("total_amount"), r.Get<decimal>("supplier_stated_total"),
        r.Get<decimal>("paid_amount"), r.Get<decimal>("outstanding_amount"), r.Get<bool>("has_variance"), r.Get<string>("variance_reason"), r.Get<Guid?>("variance_approved_by"), r.Get<DateOnly?>("business_date"),
        r.Get<DateTimeOffset?>("posted_at"), r.Get<Guid?>("posted_by"), r.Get<DateTimeOffset?>("cancelled_at"), r.Get<Guid?>("cancelled_by"), r.Get<string>("cancellation_reason"),
        r.Get<DateTimeOffset>("created_at"), r.Get<Guid>("created_by"), r.Get<DateTimeOffset>("updated_at"), r.ETag(), []);
}
