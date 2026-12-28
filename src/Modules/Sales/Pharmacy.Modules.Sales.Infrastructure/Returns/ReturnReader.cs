using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <summary>A return of a completed sale.</summary>
/// <param name="ReturnNumber">Null until it is completed.</param>
/// <param name="BusinessDate">Of the completion, or of the request while it is not completed.</param>
/// <param name="OutOfWindow">Requested after the return window; <paramref name="OverrideReason"/> says why it is accepted.</param>
/// <param name="CashSessionId">The drawer that paid the refund.</param>
/// <param name="Approval">Null when nobody approved it.</param>
/// <param name="SuggestedRefunds">Only for one return that waits: how the sale was paid, for the person who approves it (FR-06-050).</param>
/// <param name="RefundableCards">Only for one return that waits: the cards of the sale with what can still go back to each.</param>
/// <param name="OtherReturnsTotal">Only for one return that waits: refunds of the other returns of the sale, because the approval limit is for all of them together (FR-06-049).</param>
public sealed record SalesReturnDetail(
    Guid Id, string? ReturnNumber, string Status, Guid SaleId, string InvoiceNumber, DateOnly BusinessDate, string Reason, bool OutOfWindow, string? OverrideReason,
    decimal RefundTotal, decimal TaxRefundTotal, DateTimeOffset CreatedAt, Guid CreatedByUserId, string CreatedByName, DateTimeOffset? CompletedAt, Guid? CashSessionId,
    ReturnApproval? Approval, ReturnRejection? Rejection, IReadOnlyList<SalesReturnLine> Lines, IReadOnlyList<SaleRefund> Refunds, IReadOnlyList<SalePrint> Prints,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SuggestedRefund>? SuggestedRefunds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<RefundableCard>? RefundableCards = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OtherReturnsTotal = null);

public sealed record ReturnApproval(DateTimeOffset ApprovedAt, Guid ApprovedByUserId);

public sealed record ReturnRejection(DateTimeOffset RejectedAt, Guid RejectedByUserId, string Reason);

/// <param name="Disposition"><c>PendingInspection</c>, <c>Restocked</c> or <c>Discarded</c>.</param>
/// <param name="CostAmount">Left out, like <paramref name="UnitCost"/>, without <c>sales.sales.read-cost</c>.</param>
public sealed record SalesReturnLine(
    Guid Id, int LineNumber, Guid SaleLineId, Guid AllocationId, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, bool IsControlled, string BaseUnitNameEn, string? BaseUnitNameAr,
    Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, decimal RefundAmount, decimal TaxRefundAmount,
    string Disposition, DateTimeOffset? DispositionAt, Guid? DispositionByUserId, string? DispositionNote,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCost, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? CostAmount);

/// <summary>Reads stored returns.</summary>
internal static class ReturnReader
{
    /// <summary>Null when the branch has no such return.</summary>
    public static async Task<SalesReturnDetail?> FindAsync(DbSession s, Guid organizationId, Guid branchId, Guid returnId, bool withCosts)
    {
        (string, object?)[] key = [("o", organizationId), ("id", returnId)];
        var lines = await s.QueryAsync("""
            SELECT n.*, l.medicine_id, l.medicine_name_en, l.medicine_name_ar, l.is_controlled, l.base_unit_name_en, l.base_unit_name_ar, a.batch_number, a.expiry_date
            FROM sales.sales_return_lines n JOIN sales.sale_lines l ON l.id = n.sale_line_id JOIN sales.sale_line_allocations a ON a.id = n.sale_line_allocation_id
            WHERE n.organization_id = @o AND n.sales_return_id = @id ORDER BY n.line_number
            """, r => new SalesReturnLine(
                r.Get<Guid>("id"), r.Get<int>("line_number"), r.Get<Guid>("sale_line_id"), r.Get<Guid>("sale_line_allocation_id"), r.Get<Guid>("medicine_id"), r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"),
                r.Get<bool>("is_controlled"), r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"), r.Get<Guid>("batch_id"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"),
                r.Get<int>("quantity_base_units"), r.Get<decimal>("refund_amount"), r.Get<decimal>("tax_refund_amount"), r.Get<string>("disposition")!, r.Get<DateTimeOffset?>("disposition_at"),
                r.Get<Guid?>("disposition_by"), r.Get<string>("disposition_note"), withCosts ? r.Get<decimal>("unit_cost") : null, withCosts ? r.Get<decimal>("cost_amount") : null), key);
        var refunds = await s.QueryAsync("SELECT id, method, amount, terminal_reference FROM sales.refunds WHERE organization_id = @o AND sales_return_id = @id ORDER BY sequence",
            r => new SaleRefund(r.GetGuid(0), r.GetString(1), r.GetDecimal(2), r.Get<string>("terminal_reference")), key);
        var prints = await s.QueryAsync("SELECT copy_number, format, language, printed_at, printed_by FROM sales.sales_return_print_records WHERE organization_id = @o AND sales_return_id = @id ORDER BY copy_number",
            r => new SalePrint(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), r.GetGuid(4)), key);
        return await s.FirstAsync("""
            SELECT t.*, s.invoice_number FROM sales.sales_returns t JOIN sales.sales s ON s.id = t.sale_id WHERE t.organization_id = @o AND t.branch_id = @b AND t.id = @id
            """, r => new SalesReturnDetail(
                r.Get<Guid>("id"), r.Get<string>("return_number"), r.Get<string>("status")!, r.Get<Guid>("sale_id"), r.Get<string>("invoice_number")!, r.Get<DateOnly>("business_date"), r.Get<string>("reason")!,
                r.Get<bool>("out_of_window"), r.Get<string>("override_reason"), r.Get<decimal>("refund_total"), r.Get<decimal>("tax_refund_total"), r.Get<DateTimeOffset>("created_at"), r.Get<Guid>("created_by"),
                r.Get<string>("created_by_name")!, r.Get<DateTimeOffset?>("completed_at"), r.Get<Guid?>("cash_session_id"),
                r.Get<DateTimeOffset?>("approved_at") is { } approved ? new ReturnApproval(approved, r.Get<Guid>("approved_by")) : null,
                r.Get<DateTimeOffset?>("rejected_at") is { } rejected ? new ReturnRejection(rejected, r.Get<Guid>("rejected_by"), r.Get<string>("rejection_reason")!) : null, lines, refunds, prints),
            [.. key, ("b", branchId)]);
    }
}
