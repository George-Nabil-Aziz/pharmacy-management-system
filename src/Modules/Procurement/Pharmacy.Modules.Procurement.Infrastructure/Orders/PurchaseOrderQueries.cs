using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <param name="Number">Part of the order number.</param>
/// <param name="MedicineId">Orders with a line of this medicine.</param>
public sealed record PurchaseOrderFilter(string? Status, Guid? SupplierId, string? Number, Guid? MedicineId, int? Page, int? PageSize);

public sealed record PurchaseOrderListItem(
    Guid Id, string Status, string Number, ReceiptSupplier Supplier, DateOnly? ExpectedDeliveryDate, decimal TotalAmount, int LineCount, DateTimeOffset CreatedAt, Guid CreatedBy);

/// <summary>The purchase orders of a branch, newest first.</summary>
public sealed class PurchaseOrderQueries(Db db)
{
    private const string From = """
         FROM procurement.purchase_orders p JOIN procurement.suppliers s ON s.organization_id = p.organization_id AND s.id = p.supplier_id
         WHERE p.organization_id = @o AND p.branch_id = @b
           AND (@status::text IS NULL OR p.status = @status)
           AND (@supplier::uuid IS NULL OR p.supplier_id = @supplier)
           AND (@number::text IS NULL OR position(@number IN p.number) > 0)
           AND (@medicine::uuid IS NULL OR EXISTS (
               SELECT 1 FROM procurement.purchase_order_lines l WHERE l.organization_id = @o AND l.medicine_id = @medicine AND l.purchase_order_id = p.id))
        """;

    public async Task<Result<Page<PurchaseOrderListItem>>> ListAsync(Actor actor, Guid branchId, PurchaseOrderFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var valid = filter.Status is null or "Draft" or "Submitted" or "Approved" or "PartiallyReceived" or "Received" or "Closed" or "Cancelled";
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((valid ? paging.Error : Errors.Validation(("status", "COMMON.INVALID_ENUM"))) is { } invalid)
        {
            return Result<Page<PurchaseOrderListItem>>.Failure(invalid);
        }

        var number = BatchFormat.LatinDigits(filter.Number).Trim().ToUpperInvariant();
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("status", filter.Status), ("supplier", filter.SupplierId), ("number", number.Length > 0 ? number : null), ("medicine", filter.MedicineId),
            ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
        var items = await s.QueryAsync($"""
            SELECT p.*, {ReceiptSupplier.Columns}, (SELECT count(*)::integer FROM procurement.purchase_order_lines l WHERE l.purchase_order_id = p.id) AS line_count
            {From} ORDER BY p.created_at DESC, p.id LIMIT @limit OFFSET @offset
            """, Map, parameters);
        return Result<Page<PurchaseOrderListItem>>.Success(new Page<PurchaseOrderListItem>(items, paging.Value.Number, paging.Value.Size, total));
    }

    private static PurchaseOrderListItem Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number")!, ReceiptSupplier.Map(r), r.Get<DateOnly?>("expected_delivery_date"), r.Get<decimal>("total_amount"), r.Get<int>("line_count"),
        r.Get<DateTimeOffset>("created_at"), r.Get<Guid>("created_by"));
}
