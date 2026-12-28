using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <summary>A batch of a sale line.</summary>
internal sealed record SoldBatch(Guid AllocationId, Guid SaleLineId, Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int Quantity, int Returned, decimal UnitCost)
{
    public int Returnable => Quantity - Returned;
}

/// <param name="Sold">With the returns that wait for an approval.</param>
internal sealed record SoldSaleLine(
    Guid Id, int LineNumber, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, bool IsControlled, int PackSize, string BaseUnitNameEn, string? BaseUnitNameAr, SoldLine Sold, IReadOnlyList<SoldBatch> Batches)
{
    public int Returnable => Sold.Quantity - Sold.ReturnedQuantity;
}

/// <summary>What was sold, paid, returned and refunded of a sale. Lock the sale first when something will be changed with it.</summary>
/// <param name="Refunded">By method, of completed returns.</param>
internal sealed record ReturnableSale(IReadOnlyList<SoldSaleLine> Lines, IReadOnlyList<PaidWith> Payments, IReadOnlyDictionary<string, decimal> Refunded)
{
    /// <summary>The refunds of all returns that were not rejected. It cannot change while the sale is locked.</summary>
    public decimal ReturnsTotal => Lines.Sum(l => l.Sold.ReturnedAmount);

    public static async Task<ReturnableSale> ReadAsync(DbSession s, Guid organizationId, Guid saleId)
    {
        (string, object?)[] key = [("o", organizationId), ("id", saleId)];
        var batches = (await s.QueryAsync("""
            SELECT a.id, a.sale_line_id, a.batch_id, a.batch_number, a.expiry_date, a.quantity_base_units, a.returned_quantity_base_units, a.unit_cost
            FROM sales.sale_line_allocations a JOIN sales.sale_lines l ON l.id = a.sale_line_id WHERE l.organization_id = @o AND l.sale_id = @id ORDER BY a.expiry_date DESC, a.id
            """, r => new SoldBatch(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetInt32(5), r.GetInt32(6), r.GetDecimal(7)), key)).ToLookup(b => b.SaleLineId);
        var lines = await s.QueryAsync("""
            SELECT l.*, COALESCE(r.amount, 0) AS returned_amount, COALESCE(r.tax, 0) AS returned_tax
            FROM sales.sale_lines l LEFT JOIN LATERAL (
                SELECT sum(n.refund_amount) AS amount, sum(n.tax_refund_amount) AS tax FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id
                WHERE n.organization_id = l.organization_id AND n.sale_line_id = l.id AND t.status <> 'Rejected') r ON true
            WHERE l.organization_id = @o AND l.sale_id = @id ORDER BY l.line_number
            """, r => new SoldSaleLine(
                r.Get<Guid>("id"), r.Get<int>("line_number"), r.Get<Guid>("medicine_id"), r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"), r.Get<bool>("is_controlled"), r.Get<int>("pack_size"),
                r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"),
                new SoldLine(r.Get<int>("quantity_base_units"), r.Get<decimal>("total_amount"), r.Get<decimal>("tax_amount"), r.Get<int>("returned_quantity_base_units"), r.Get<decimal>("returned_amount"), r.Get<decimal>("returned_tax")),
                [.. batches[r.Get<Guid>("id")]]), key);
        var (payments, refunded) = await PaymentsAsync(s, organizationId, saleId);
        return new ReturnableSale(lines, payments, refunded);
    }

    public static async Task<(IReadOnlyList<PaidWith> Payments, IReadOnlyDictionary<string, decimal> Refunded)> PaymentsAsync(DbSession s, Guid organizationId, Guid saleId)
    {
        (string, object?)[] key = [("o", organizationId), ("id", saleId)];
        var payments = await s.QueryAsync("SELECT method, amount, card_last4 FROM sales.payments WHERE organization_id = @o AND sale_id = @id ORDER BY sequence",
            r => new PaidWith(r.GetString(0), r.GetDecimal(1), r.Get<string>("card_last4")), key);
        var refunded = await s.QueryAsync("""
            SELECT f.method, sum(f.amount) FROM sales.refunds f JOIN sales.sales_returns t ON t.id = f.sales_return_id WHERE t.organization_id = @o AND t.sale_id = @id GROUP BY f.method
            """, r => (Method: r.GetString(0), Amount: r.GetDecimal(1)), key);
        return (payments, refunded.ToDictionary(r => r.Method, r => r.Amount));
    }
}
