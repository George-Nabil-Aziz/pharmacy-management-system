using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <param name="Status">The status now: a draft of a supplier that is <c>Inactive</c> cannot be posted.</param>
public sealed record ReceiptSupplier(Guid Id, string Code, string? NameAr, string? NameEn, string Status)
{
    internal const string Columns = "s.id AS supplier_id, s.code AS supplier_code, s.name_ar AS supplier_name_ar, s.name_en AS supplier_name_en, s.is_active AS supplier_active";

    internal static ReceiptSupplier Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("supplier_id"), r.Get<string>("supplier_code")!, r.Get<string>("supplier_name_ar"), r.Get<string>("supplier_name_en"), r.Get<bool>("supplier_active") ? "Active" : "Inactive");
}

/// <summary>The medicine as it is now. Its <see cref="PackSize"/> differs from that of the line when it changed after the line was saved.</summary>
public sealed record ReceiptMedicine(
    Guid Id, string Code, string TradeNameEn, string? TradeNameAr, string? StrengthText, string BaseUnitNameEn, string? BaseUnitNameAr, int PackSize, bool IsActive)
{
    internal static ReceiptMedicine Of(CatalogMedicine m)
        => new(m.Id, m.Code, m.TradeNameEn, m.TradeNameAr, m.StrengthText, m.BaseUnitNameEn, m.BaseUnitNameAr, m.PackSize, m.IsActive);
}

/// <summary>A line with its amounts, without tax. <c>RemainingShelfLifeDays</c> and the batch are known after posting; <c>ShelfLifeOverrideBy</c> is set only when the override was needed.</summary>
public sealed record ReceiptLineView(
    Guid Id, ReceiptMedicine Medicine, int PackSize, string BatchNumber, DateOnly ExpiryDate, DateOnly? ManufactureDate, int PaidPacks, int BonusPacks, decimal UnitCostPerPack, decimal DiscountPercent,
    decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, int ReceivedBaseUnits, decimal EffectiveUnitCost, Guid? BatchId, int? RemainingShelfLifeDays, string? ShelfLifeOverrideReason, Guid? ShelfLifeOverrideBy, int InvoicedPaidPacks)
{
    public string? InvoicingStatus => Domain.InvoicingStatus.Of(InvoicedPaidPacks, PaidPacks);

    internal const string Select = "SELECT * FROM procurement.goods_receipt_lines WHERE organization_id = @o AND goods_receipt_id = @id ORDER BY line_no";

    internal static ReceiptLineView Map(NpgsqlDataReader r, IReadOnlyDictionary<Guid, CatalogMedicine> medicines) => new(
        r.Get<Guid>("id"), ReceiptMedicine.Of(medicines[r.Get<Guid>("medicine_id")]), r.Get<int>("pack_size"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"),
        r.Get<DateOnly?>("manufacture_date"), r.Get<int>("paid_packs"), r.Get<int>("bonus_packs"), r.Get<decimal>("unit_cost_per_pack"), r.Get<decimal>("discount_percent"), r.Get<decimal>("gross_amount"),
        r.Get<decimal>("discount_amount"), r.Get<decimal>("net_amount"), r.Get<int>("received_base_units"), r.Get<decimal>("effective_unit_cost"), r.Get<Guid?>("batch_id"),
        r.Get<int?>("remaining_shelf_life_days"), r.Get<string>("shelf_life_override_reason"), r.Get<Guid?>("shelf_life_override_by"), r.Get<int>("invoiced_paid_packs"));
}

/// <summary>A goods receipt with its lines. <see cref="Etag"/> is part of the body because the answer to a posting is stored and replayed.</summary>
public sealed record ReceiptView(
    Guid Id, string Status, string? Number, ReceiptSupplier Supplier, string? SupplierDeliveryNoteNumber, string? SupplierInvoiceReference, DateOnly SupplierDeliveryDate, string? Notes, decimal TotalNetAmount,
    DateOnly? BusinessDate, DateTimeOffset? PostedAt, Guid? PostedBy, DateTimeOffset? ReversedAt, Guid? ReversedBy, string? ReversalReason, DateTimeOffset CreatedAt, Guid CreatedBy, DateTimeOffset UpdatedAt,
    string Etag, IReadOnlyList<ReceiptLineView> Lines)
{
    /// <summary>How much of a posted receipt posted supplier invoices contain; null for other receipts and when nothing was paid for (FR-05-038).</summary>
    public string? InvoicingStatus => Status == "Posted" ? Domain.InvoicingStatus.Of(Lines.Sum(l => (long)l.InvoicedPaidPacks), Lines.Sum(l => (long)l.PaidPacks)) : null;

    internal const string Select = $"""
        SELECT r.*, r.xmin::text AS etag, {ReceiptSupplier.Columns}
        FROM procurement.goods_receipts r JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
        WHERE r.organization_id = @o AND r.branch_id = @b AND r.id = @id
        """;

    internal static ReceiptView Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number"), ReceiptSupplier.Map(r), r.Get<string>("supplier_delivery_note_number"), r.Get<string>("supplier_invoice_reference"),
        r.Get<DateOnly>("supplier_delivery_date"), r.Get<string>("notes"), r.Get<decimal>("total_net_amount"), r.Get<DateOnly?>("business_date"), r.Get<DateTimeOffset?>("posted_at"), r.Get<Guid?>("posted_by"),
        r.Get<DateTimeOffset?>("reversed_at"), r.Get<Guid?>("reversed_by"), r.Get<string>("reversal_reason"), r.Get<DateTimeOffset>("created_at"), r.Get<Guid>("created_by"), r.Get<DateTimeOffset>("updated_at"),
        r.ETag(), []);
}
