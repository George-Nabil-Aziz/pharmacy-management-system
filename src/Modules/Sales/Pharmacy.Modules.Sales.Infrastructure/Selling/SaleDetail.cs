using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>A sale as it was completed: names, prices, tax rates and costs are the copies made at that moment. Cost fields are left out without <c>sales.sales.read-cost</c>.</summary>
/// <param name="Patient">The linked patient with the name of that day; null for a sale without one. Allergies are never part of a sale.</param>
/// <param name="Void">Null when the sale is not voided.</param>
/// <param name="Cogs">Cost of the goods sold.</param>
/// <param name="GrossProfit">Net amount minus <paramref name="Cogs"/>; can be negative.</param>
/// <param name="NetCogs"><paramref name="Cogs"/> without what returns brought back on the shelf (BR-06-032).</param>
/// <param name="ReturnLoss">Cost of returned goods that were discarded. Items that wait for their inspection are in neither.</param>
/// <param name="Returns">Also the ones that wait for an approval or were rejected.</param>
public sealed record SaleDetail(
    Guid Id, string InvoiceNumber, string Status, DateOnly BusinessDate, DateTimeOffset CompletedAt, Guid CashierUserId, string CashierName, Guid CashSessionId, LinkedPatientName? Patient, bool PricesIncludeTax,
    decimal GrossAmount, decimal LineDiscountTotal, decimal InvoiceDiscountAmount, decimal NetAmount, decimal TaxAmount, decimal TotalAmount, decimal ChangeAmount,
    decimal DiscountPercent, Guid? DiscountOverrideId, string? DiscountReason, SaleVoid? Void, IReadOnlyList<SaleDetailLine> Lines, IReadOnlyList<SalePayment> Payments, IReadOnlyList<SalePrint> Prints, IReadOnlyList<SaleReturn> Returns,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Cogs, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? GrossProfit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? NetCogs, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ReturnLoss);

public sealed record LinkedPatientName(Guid Id, string FullName);

/// <param name="ReturnNumber">Null until the return is completed.</param>
public sealed record SaleReturn(Guid Id, string? ReturnNumber, string Status, DateOnly BusinessDate, decimal RefundTotal, IReadOnlyList<SaleRefund> Refunds);

public sealed record SaleRefund(Guid Id, string Method, decimal Amount, string? TerminalReference);

public sealed record SaleVoid(DateTimeOffset VoidedAt, Guid VoidedByUserId, string Reason);

/// <param name="CartLine">Lines with the same number come from one cart line, whose batches had different prices.</param>
/// <param name="Prescription">Null for a line without a prescription.</param>
/// <param name="BatchReason">Why somebody picked the batch (US-06-15); null when the system chose the first to expire.</param>
/// <param name="ReturnedQuantityBaseUnits">Already returned, also by a return that waits for an approval; the rest can still be returned.</param>
public sealed record SaleDetailLine(
    Guid Id, int LineNumber, int CartLine, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, bool IsRxOnly, bool IsControlled, string Unit, int PackSize, string BaseUnitNameEn, string? BaseUnitNameAr,
    int Quantity, int QuantityBaseUnits, decimal UnitPrice, decimal GrossAmount, decimal LineDiscountAmount, decimal InvoiceDiscountShare, decimal NetAmount,
    string TaxCategoryCode, decimal TaxRatePercent, decimal TaxAmount, decimal TotalAmount, int ReturnedQuantityBaseUnits, DispensedItem? Prescription, string? BatchReason, IReadOnlyList<SaleBatch> Batches,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Cogs, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? GrossProfit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? NetCogs, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ReturnLoss);

/// <summary>The prescription item a line was dispensed for. Several lines can have the same one.</summary>
/// <param name="RemainingBaseUnits">Left to dispense after this sale, for the receipt (US-06-27).</param>
public sealed record DispensedItem(Guid ItemId, string PrescriptionNumber, int RemainingBaseUnits);

/// <param name="IsFefoOverride">Another batch would have expired first.</param>
public sealed record SaleBatch(
    Guid Id, Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, int ReturnedQuantityBaseUnits, bool IsFefoOverride,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCost, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CostAmount);

/// <param name="Amount">For cash, what stayed in the drawer. Negative for the reversal of a voided sale.</param>
public sealed record SalePayment(Guid Id, int Sequence, string Method, decimal Amount, decimal? TenderedAmount, decimal? ChangeAmount, string? TerminalReference, string? CardLast4, Guid? ReversalOfPaymentId);

/// <param name="CopyNumber">0 is the original.</param>
public sealed record SalePrint(int CopyNumber, string Format, string Language, DateTimeOffset PrintedAt, Guid PrintedBy);

/// <summary>Reads stored sales.</summary>
internal static class SaleReader
{
    /// <summary>Null when the branch has no such sale.</summary>
    public static async Task<SaleDetail?> FindAsync(DbSession s, Guid organizationId, Guid branchId, Guid saleId, bool withCosts)
    {
        (string, object?)[] key = [("o", organizationId), ("id", saleId)];
        var payments = await s.QueryAsync("""
            SELECT id, sequence, method, amount, tendered_amount, change_amount, terminal_reference, card_last4, reversal_of_payment_id
            FROM sales.payments WHERE organization_id = @o AND sale_id = @id ORDER BY sequence
            """, r => new SalePayment(r.GetGuid(0), r.GetInt32(1), r.GetString(2), r.GetDecimal(3), r.Get<decimal?>("tendered_amount"), r.Get<decimal?>("change_amount"),
                r.Get<string>("terminal_reference"), r.Get<string>("card_last4"), r.Get<Guid?>("reversal_of_payment_id")), key);
        var prints = await s.QueryAsync("SELECT copy_number, format, language, printed_at, printed_by FROM sales.sale_print_records WHERE organization_id = @o AND sale_id = @id ORDER BY copy_number",
            r => new SalePrint(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), r.GetGuid(4)), key);
        var batches = (await s.QueryAsync("""
            SELECT a.sale_line_id, a.id, a.batch_id, a.batch_number, a.expiry_date, a.quantity_base_units, a.returned_quantity_base_units, a.unit_cost, a.cost_amount, a.is_fefo_override
            FROM sales.sale_line_allocations a JOIN sales.sale_lines l ON l.id = a.sale_line_id WHERE l.organization_id = @o AND l.sale_id = @id ORDER BY a.expiry_date, a.batch_number, a.id
            """, r => (LineId: r.GetGuid(0), Batch: new SaleBatch(r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetInt32(5), r.GetInt32(6), r.GetBoolean(9),
                withCosts ? r.GetDecimal(7) : null, withCosts ? r.GetDecimal(8) : null)), key)).ToLookup(b => b.LineId, b => b.Batch);
        var refunds = (await s.QueryAsync("""
            SELECT f.sales_return_id, f.id, f.method, f.amount, f.terminal_reference
            FROM sales.refunds f JOIN sales.sales_returns t ON t.id = f.sales_return_id WHERE t.organization_id = @o AND t.sale_id = @id ORDER BY f.sequence
            """, r => (ReturnId: r.GetGuid(0), Refund: new SaleRefund(r.GetGuid(1), r.GetString(2), r.GetDecimal(3), r.Get<string>("terminal_reference"))), key)).ToLookup(r => r.ReturnId, r => r.Refund);
        var returns = await s.QueryAsync("SELECT id, return_number, status, business_date, refund_total FROM sales.sales_returns WHERE organization_id = @o AND sale_id = @id ORDER BY created_at, id",
            r => new SaleReturn(r.GetGuid(0), r.Get<string>("return_number"), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), [.. refunds[r.GetGuid(0)]]), key);
        var inspected = withCosts && returns.Count > 0 ? (await s.QueryAsync("""
            SELECT n.sale_line_id, n.disposition, n.cost_amount FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id
            WHERE t.organization_id = @o AND t.sale_id = @id AND n.disposition <> 'PendingInspection'
            """, r => (LineId: r.GetGuid(0), Disposition: r.GetString(1), Cost: r.GetDecimal(2)), key)) : [];
        var lines = await s.QueryAsync("SELECT * FROM sales.sale_lines WHERE organization_id = @o AND sale_id = @id ORDER BY line_number", r =>
        {
            var (id, net) = (r.Get<Guid>("id"), r.Get<decimal>("net_amount"));
            decimal? cogs = withCosts ? batches[id].Sum(b => b.CostAmount!.Value) : null;
            return new SaleDetailLine(
                id, r.Get<int>("line_number"), r.Get<int>("cart_line"), r.Get<Guid>("medicine_id"), r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"), r.Get<bool>("is_rx_only"), r.Get<bool>("is_controlled"),
                r.Get<string>("unit")!, r.Get<int>("pack_size"), r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"), r.Get<int>("quantity"), r.Get<int>("quantity_base_units"),
                r.Get<decimal>("unit_price"), r.Get<decimal>("gross_amount"), r.Get<decimal>("line_discount_amount"), r.Get<decimal>("invoice_discount_share"), net,
                r.Get<string>("tax_category_code")!, r.Get<decimal>("tax_rate_percent"), r.Get<decimal>("tax_amount"), r.Get<decimal>("total_amount"), r.Get<int>("returned_quantity_base_units"),
                r.Get<Guid?>("prescription_item_id") is { } item ? new DispensedItem(item, r.Get<string>("prescription_number")!, r.Get<int>("prescription_remaining_base_units")) : null, r.Get<string>("batch_reason"),
                [.. batches[id]], cogs, net - cogs, cogs - CostOf("Restocked"), withCosts ? CostOf("Discarded") : null);

            decimal CostOf(string disposition) => inspected.Where(i => i.LineId == id && i.Disposition == disposition).Sum(i => i.Cost);
        }, key);
        return await s.FirstAsync("SELECT * FROM sales.sales WHERE organization_id = @o AND branch_id = @b AND id = @id", r =>
        {
            var net = r.Get<decimal>("net_amount");
            decimal? cogs = withCosts ? lines.Sum(l => l.Cogs!.Value) : null;
            return new SaleDetail(
                r.Get<Guid>("id"), r.Get<string>("invoice_number")!, r.Get<string>("status")!, r.Get<DateOnly>("business_date"), r.Get<DateTimeOffset>("completed_at"), r.Get<Guid>("cashier_user_id"),
                r.Get<string>("cashier_name")!, r.Get<Guid>("cash_session_id"),
                r.Get<Guid?>("patient_id") is { } patient ? new LinkedPatientName(patient, r.Get<string>("patient_name")!) : null, r.Get<bool>("prices_include_tax"), r.Get<decimal>("gross_amount"), r.Get<decimal>("line_discount_total"),
                r.Get<decimal>("invoice_discount_amount"), net, r.Get<decimal>("tax_amount"), r.Get<decimal>("total_amount"), payments.Sum(p => p.ChangeAmount ?? 0),
                r.Get<decimal>("discount_percent"), r.Get<Guid?>("discount_override_id"), r.Get<string>("discount_reason"),
                r.Get<DateTimeOffset?>("voided_at") is { } at ? new SaleVoid(at, r.Get<Guid>("voided_by_user_id"), r.Get<string>("void_reason")!) : null, lines, payments, prints, returns,
                cogs, net - cogs, withCosts ? lines.Sum(l => l.NetCogs!.Value) : null, withCosts ? lines.Sum(l => l.ReturnLoss!.Value) : null);
        }, [.. key, ("b", branchId)]);
    }
}
