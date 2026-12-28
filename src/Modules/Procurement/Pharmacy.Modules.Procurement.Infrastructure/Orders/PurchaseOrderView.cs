using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <param name="PackSize">When the line was saved; that of the medicine is the one now.</param>
/// <param name="ReceivedPaidPacks">Of the posted receipts.</param>
/// <param name="OutstandingPacks">Ordered and not received yet, never negative.</param>
public sealed record PurchaseOrderLineView(
    Guid Id, ReceiptMedicine Medicine, int PackSize, int OrderedPacks, int ExpectedBonusPacks, decimal ExpectedUnitCostPerPack, decimal LineAmount, int ReceivedPaidPacks, int ReceivedBonusPacks,
    int OutstandingPacks)
{
    internal const string Select = "SELECT * FROM procurement.purchase_order_lines WHERE organization_id = @o AND purchase_order_id = @id ORDER BY line_no";

    internal static PurchaseOrderLineView Map(NpgsqlDataReader r, IReadOnlyDictionary<Guid, CatalogMedicine> medicines)
    {
        var (ordered, received) = (r.Get<int>("ordered_packs"), r.Get<int>("received_paid_packs"));
        return new(
            r.Get<Guid>("id"), ReceiptMedicine.Of(medicines[r.Get<Guid>("medicine_id")]), r.Get<int>("pack_size"), ordered, r.Get<int>("expected_bonus_packs"), r.Get<decimal>("expected_unit_cost_per_pack"),
            r.Get<decimal>("line_amount"), received, r.Get<int>("received_bonus_packs"), Math.Max(ordered - received, 0));
    }
}

/// <summary>A purchase order with its lines; amounts are without tax. <see cref="Etag"/> is part of the body because the answer to a creation is stored and replayed.</summary>
/// <param name="ApprovalMode"><c>Manual</c>, or <c>BelowThreshold</c> when nobody had to approve it.</param>
/// <param name="RejectionReason">Of a draft that was sent back.</param>
/// <param name="EditedBy">Who changed the draft after its creation; none of them may approve it.</param>
public sealed record PurchaseOrderView(
    Guid Id, string Status, string Number, ReceiptSupplier Supplier, DateOnly? ExpectedDeliveryDate, string? Notes, decimal TotalAmount, DateTimeOffset? SubmittedAt, Guid? SubmittedBy,
    Guid? CreditLimitAcknowledgedBy, string? ApprovalMode, DateTimeOffset? ApprovedAt, Guid? ApprovedBy, DateTimeOffset? RejectedAt, Guid? RejectedBy, string? RejectionReason, DateTimeOffset? CancelledAt,
    Guid? CancelledBy, string? CancellationReason, DateTimeOffset? ClosedAt, Guid? ClosedBy, string? CloseReason, DateTimeOffset CreatedAt, Guid CreatedBy, IReadOnlyList<Guid> EditedBy, string Etag,
    IReadOnlyList<PurchaseOrderLineView> Lines)
{
    internal const string Select = $"""
        SELECT p.*, p.xmin::text AS etag, {ReceiptSupplier.Columns}
        FROM procurement.purchase_orders p JOIN procurement.suppliers s ON s.organization_id = p.organization_id AND s.id = p.supplier_id
        WHERE p.organization_id = @o AND p.branch_id = @b AND p.id = @id
        """;

    internal static PurchaseOrderView Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number")!, ReceiptSupplier.Map(r), r.Get<DateOnly?>("expected_delivery_date"), r.Get<string>("notes"), r.Get<decimal>("total_amount"),
        r.Get<DateTimeOffset?>("submitted_at"), r.Get<Guid?>("submitted_by"), r.Get<Guid?>("credit_limit_acknowledged_by"), r.Get<string>("approval_mode"), r.Get<DateTimeOffset?>("approved_at"),
        r.Get<Guid?>("approved_by"), r.Get<DateTimeOffset?>("rejected_at"), r.Get<Guid?>("rejected_by"), r.Get<string>("rejection_reason"), r.Get<DateTimeOffset?>("cancelled_at"),
        r.Get<Guid?>("cancelled_by"), r.Get<string>("cancellation_reason"), r.Get<DateTimeOffset?>("closed_at"), r.Get<Guid?>("closed_by"), r.Get<string>("close_reason"), r.Get<DateTimeOffset>("created_at"),
        r.Get<Guid>("created_by"), r.Get<Guid[]>("edited_by")!, r.ETag(), []);
}

/// <summary>What is still to come of an order, to fill in a goods receipt (FR-05-033). For users who receive goods and may not see orders.</summary>
public sealed record ReceivableOrder(Guid Id, string Number, string Status, ReceiptSupplier Supplier, IReadOnlyList<PurchaseOrderLineView> Lines);
