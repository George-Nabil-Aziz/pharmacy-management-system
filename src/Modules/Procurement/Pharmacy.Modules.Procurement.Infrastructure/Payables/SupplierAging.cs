using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Procurement.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payables;

/// <summary>
/// Balances and aging of all suppliers on a date (US-05-21, US-09-13). What was open on that date is rebuilt from the dates of
/// the ledger entries and allocations, not read from the invoices, which only know what is open now.
/// </summary>
public sealed class SupplierAging(Db db) : ISupplierAging
{
    private const string Query = """
        WITH entries AS MATERIALIZED (
            SELECT supplier_id, entry_type, source_document_id, credit - debit AS amount FROM procurement.supplier_ledger_entries
            WHERE organization_id = @o AND business_date <= @date AND (@b::uuid IS NULL OR branch_id = @b)),
        invoiced AS (
            SELECT supplier_id, source_document_id AS id, sum(amount) AS amount FROM entries WHERE entry_type IN ('Invoice', 'InvoiceCancellation') GROUP BY supplier_id, source_document_id),
        allocated AS (
            SELECT supplier_invoice_id AS id, sum(amount) AS amount FROM procurement.supplier_payment_allocations WHERE organization_id = @o AND business_date <= @date GROUP BY supplier_invoice_id),
        invoices AS (
            SELECT n.supplier_id, COALESCE(a.amount, 0) AS paid, n.amount - COALESCE(a.amount, 0) AS open, @date - COALESCE(i.due_date, @date) AS late
            FROM invoiced n LEFT JOIN allocated a ON a.id = n.id LEFT JOIN procurement.supplier_invoices i ON i.organization_id = @o AND i.id = n.id),
        buckets AS (
            SELECT supplier_id, sum(paid) AS paid, sum(open) FILTER (WHERE late <= 0) AS not_due, sum(open) FILTER (WHERE late BETWEEN 1 AND 30) AS days_30, sum(open) FILTER (WHERE late BETWEEN 31 AND 60) AS days_60,
                sum(open) FILTER (WHERE late BETWEEN 61 AND 90) AS days_90, sum(open) FILTER (WHERE late > 90) AS over_90
            FROM invoices GROUP BY supplier_id),
        ledger AS (
            SELECT supplier_id, sum(amount) AS balance, COALESCE(sum(amount) FILTER (WHERE entry_type = 'OpeningBalance' AND amount > 0), 0) AS opening,
                COALESCE(-sum(amount) FILTER (WHERE entry_type IN ('Payment', 'PaymentReversal', 'DebitNote') OR (entry_type = 'OpeningBalance' AND amount < 0)), 0) AS credits
            FROM entries GROUP BY supplier_id),
        result AS (
            SELECT l.supplier_id, l.opening, COALESCE(b.not_due, 0) AS not_due, COALESCE(b.days_30, 0) AS days_30, COALESCE(b.days_60, 0) AS days_60, COALESCE(b.days_90, 0) AS days_90, COALESCE(b.over_90, 0) AS over_90,
                l.credits - COALESCE(b.paid, 0) AS unapplied, l.balance
            FROM ledger l LEFT JOIN buckets b ON b.supplier_id = l.supplier_id)
        SELECT s.id, s.code, s.name_ar, s.name_en, r.opening, r.not_due, r.days_30, r.days_60, r.days_90, r.over_90, r.unapplied, r.balance
        FROM result r JOIN procurement.suppliers s ON s.organization_id = @o AND s.id = r.supplier_id
        WHERE (r.opening, r.not_due, r.days_30, r.days_60, r.days_90, r.over_90, r.unapplied) <> (0, 0, 0, 0, 0, 0, 0)
        ORDER BY COALESCE(s.name_ar, s.name_en), s.id
        """;

    public async Task<IReadOnlyList<SupplierAgingRow>> GetAsync(Guid organizationId, Guid? branchId, DateOnly asOf, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync(Query, r => new SupplierAgingRow(r.GetGuid(0), r.GetString(1), r.Get<string>("name_ar"), r.Get<string>("name_en"),
            r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9), r.GetDecimal(10), r.GetDecimal(11)), ("o", organizationId), ("b", branchId), ("date", asOf));
    }
}
