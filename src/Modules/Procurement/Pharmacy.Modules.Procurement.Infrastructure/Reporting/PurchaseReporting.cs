using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Procurement.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Reporting;

/// <summary>Sums of posted receipts, returns, payments and invoices for the reports of Finance (US-09-02, US-09-12, US-09-17).</summary>
public sealed class PurchaseReporting(Db db) : IPurchaseReporting
{
    // The value of a receipt line is what the stock ledger wrote for it: units x cost of the batch, rounded.
    private const string ReceiptLines = """
        FROM procurement.goods_receipts g JOIN procurement.goods_receipt_lines l ON l.goods_receipt_id = g.id WHERE g.organization_id = @o AND g.branch_id = @b
        """;
    private const string ReversalDate = "(g.reversed_at AT TIME ZONE @tz)::date";

    public async Task<IReadOnlyList<PurchaseDay>> GetPurchasesAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT e.business_date, s.id, s.code, s.name_ar, s.name_en, e.medicine_id, sum(e.received_units)::bigint, sum(e.received), sum(e.reversed_units)::bigint, sum(e.reversed), sum(e.returned_units)::bigint, sum(e.returned)
            FROM (
                SELECT g.business_date, g.supplier_id, l.medicine_id, l.received_base_units AS received_units, round(l.received_base_units * l.effective_unit_cost, 2) AS received, 0 AS reversed_units, 0.00 AS reversed, 0 AS returned_units, 0.00 AS returned
                {ReceiptLines} AND g.business_date BETWEEN @from AND @to
                UNION ALL
                SELECT {ReversalDate}, g.supplier_id, l.medicine_id, 0, 0.00, l.received_base_units, round(l.received_base_units * l.effective_unit_cost, 2), 0, 0.00
                {ReceiptLines} AND g.status = 'Reversed' AND {ReversalDate} BETWEEN @from AND @to
                UNION ALL
                SELECT t.business_date, t.supplier_id, n.medicine_id, 0, 0.00, 0, 0.00, n.quantity, n.line_value
                FROM procurement.supplier_returns t JOIN procurement.supplier_return_lines n ON n.supplier_return_id = t.id WHERE t.organization_id = @o AND t.branch_id = @b AND t.status = 'Posted' AND t.business_date BETWEEN @from AND @to) e
            JOIN procurement.suppliers s ON s.organization_id = @o AND s.id = e.supplier_id
            GROUP BY e.business_date, s.id, s.code, s.name_ar, s.name_en, e.medicine_id ORDER BY e.business_date, s.code, e.medicine_id
            """, r => new PurchaseDay(r.GetFieldValue<DateOnly>(0), r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetGuid(5),
                r.GetInt64(6), r.GetDecimal(7), r.GetInt64(8), r.GetDecimal(9), r.GetInt64(10), r.GetDecimal(11)), [.. Scope(organizationId, branchId, from, to), ("tz", timeZone)]);
    }

    public async Task<IReadOnlyList<SupplierPaymentDay>> GetPaymentsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT e.business_date, p.method, sum(e.debit - e.credit) FROM procurement.supplier_ledger_entries e JOIN procurement.supplier_payments p ON p.organization_id = e.organization_id AND p.id = e.source_document_id
            WHERE e.organization_id = @o AND e.branch_id = @b AND e.entry_type IN ('Payment', 'PaymentReversal') AND e.business_date BETWEEN @from AND @to GROUP BY e.business_date, p.method ORDER BY e.business_date, p.method
            """, r => new SupplierPaymentDay(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetDecimal(2)), Scope(organizationId, branchId, from, to));
    }

    public async Task<IReadOnlyList<InputTax>> GetInputTaxAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT l.tax_rate, sum(l.net_amount * e.sign), sum(l.tax_amount * e.sign)
            FROM (
                SELECT id, 1 AS sign FROM procurement.supplier_invoices WHERE organization_id = @o AND branch_id = @b AND business_date BETWEEN @from AND @to
                UNION ALL
                SELECT id, -1 FROM procurement.supplier_invoices WHERE organization_id = @o AND branch_id = @b AND business_date IS NOT NULL AND (cancelled_at AT TIME ZONE @tz)::date BETWEEN @from AND @to) e
            JOIN procurement.supplier_invoice_lines l ON l.supplier_invoice_id = e.id GROUP BY l.tax_rate ORDER BY l.tax_rate DESC
            """, r => new InputTax(r.GetDecimal(0), r.GetDecimal(1), r.GetDecimal(2)), [.. Scope(organizationId, branchId, from, to), ("tz", timeZone)]);
    }

    public async Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, string timeZone, DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT business_date FROM procurement.supplier_ledger_entries WHERE organization_id = @o AND branch_id = @b AND entry_type IN ('Payment', 'PaymentReversal') AND occurred_at >= @since
            UNION SELECT business_date FROM procurement.goods_receipts WHERE organization_id = @o AND branch_id = @b AND posted_at >= @since
            UNION SELECT (reversed_at AT TIME ZONE @tz)::date FROM procurement.goods_receipts WHERE organization_id = @o AND branch_id = @b AND reversed_at >= @since
            UNION SELECT business_date FROM procurement.supplier_returns WHERE organization_id = @o AND branch_id = @b AND posted_at >= @since
            """, r => r.GetFieldValue<DateOnly>(0), ("o", organizationId), ("b", branchId), ("tz", timeZone), ("since", since.UtcDateTime));
    }

    private static (string, object?)[] Scope(Guid organizationId, Guid branchId, DateOnly from, DateOnly to) => [("o", organizationId), ("b", branchId), ("from", from), ("to", to)];
}
