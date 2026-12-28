using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payables;

/// <summary>
/// Compares once a day what invoices and payments say with their allocations and the ledger (NFR-05-007). It reports differences
/// and changes nothing: a difference means that something wrote past the services, and a person has to find out what.
/// </summary>
public sealed partial class PayablesCheckJob(Db db, IBranchDirectory branches, TimeProvider clock, IDomainEventPublisher events, ILogger<PayablesCheckJob> logger) : IBackgroundJob
{
    private sealed record Difference(Guid OrganizationId, Guid BranchId, Guid SupplierId, string DocumentType, Guid DocumentId);

    // One statement, so one snapshot: a payment that is recorded at the same time is seen completely or not at all.
    private const string Differences = """
        WITH ledger AS (
            SELECT organization_id, source_document_id AS id, sum(credit) FILTER (WHERE entry_type = 'Invoice') AS invoiced, sum(debit) FILTER (WHERE entry_type = 'InvoiceCancellation') AS cancelled,
                sum(debit) FILTER (WHERE entry_type = 'Payment') AS paid, sum(credit) FILTER (WHERE entry_type = 'PaymentReversal') AS reversed
            FROM procurement.supplier_ledger_entries WHERE source_document_id IS NOT NULL GROUP BY organization_id, source_document_id),
        by_invoice AS (SELECT supplier_invoice_id AS id, sum(amount) AS amount FROM procurement.supplier_payment_allocations GROUP BY supplier_invoice_id),
        by_payment AS (SELECT supplier_payment_id AS id, sum(amount) AS amount FROM procurement.supplier_payment_allocations GROUP BY supplier_payment_id)
        SELECT i.organization_id, i.branch_id, i.supplier_id, 'SupplierInvoice', i.id
        FROM procurement.supplier_invoices i LEFT JOIN by_invoice a ON a.id = i.id LEFT JOIN ledger l ON l.organization_id = i.organization_id AND l.id = i.id
        WHERE i.paid_amount <> COALESCE(a.amount, 0)
           OR COALESCE(l.invoiced, 0) <> CASE WHEN i.number IS NULL THEN 0 ELSE i.total_amount END
           OR COALESCE(l.cancelled, 0) <> CASE WHEN i.number IS NOT NULL AND i.status = 'Cancelled' THEN i.total_amount ELSE 0 END
        UNION ALL
        SELECT p.organization_id, p.branch_id, p.supplier_id, 'SupplierPayment', p.id
        FROM procurement.supplier_payments p LEFT JOIN by_payment a ON a.id = p.id LEFT JOIN ledger l ON l.organization_id = p.organization_id AND l.id = p.id
        WHERE p.allocated_amount <> COALESCE(a.amount, 0) OR COALESCE(l.paid, 0) <> p.amount OR COALESCE(l.reversed, 0) <> CASE WHEN p.reversed_at IS NULL THEN 0 ELSE p.amount END
        UNION ALL
        SELECT e.organization_id, e.branch_id, e.supplier_id, 'LedgerEntry', e.id FROM procurement.supplier_ledger_entries e
        WHERE (e.entry_type IN ('Invoice', 'InvoiceCancellation') AND NOT EXISTS (SELECT 1 FROM procurement.supplier_invoices i WHERE i.id = e.source_document_id))
           OR (e.entry_type IN ('Payment', 'PaymentReversal') AND NOT EXISTS (SELECT 1 FROM procurement.supplier_payments p WHERE p.id = e.source_document_id))
        """;

    public string Name => "procurement.payables-check";

    public TimeSpan Interval => TimeSpan.FromHours(24);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        List<Difference> found;
        await using (var s = await db.OpenAsync(cancellationToken))
        {
            found = await s.QueryAsync(Differences, r => new Difference(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetGuid(4)));
        }

        foreach (var branch in found.GroupBy(d => (d.OrganizationId, d.BranchId)))
        {
            var (organizationId, branchId) = branch.Key;
            var timeZone = (await branches.ListAsync(organizationId, cancellationToken)).Single(b => b.Id == branchId).TimeZone;
            var (today, suppliers) = (new BusinessCalendar(clock).BusinessDateNow(timeZone), branch.Select(d => d.SupplierId).Distinct().Count());
            LogDifferences(logger, branch.Count(), suppliers, branchId);
            await db.TransactAsync(async s =>
            {
                // The notification only counts; the entry of the audit log says which documents.
                await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(organizationId, branchId, Guid.Empty, "PROCUREMENT.PAYABLES_DRIFT_DETECTED", "Branch", branchId, null,
                    JsonSerializer.Serialize(new { differences = branch.Count(), documents = branch.Take(100).Select(d => new { type = d.DocumentType, id = d.DocumentId, supplierId = d.SupplierId }) }), "job"), s.Ct);
                await events.PublishAsync(new NotificationRequested(s.Transaction!, organizationId, branchId, NotificationType.PayablesDriftDetected,
                    new Dictionary<string, object?> { ["supplierCount"] = suppliers, ["businessDate"] = today }, DedupKey: $"PAYABLES_DRIFT_DETECTED:{branchId}:{today:yyyy-MM-dd}"), s.Ct);
                return Result.Success();
            }, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The payables check found {Documents} documents of {Suppliers} suppliers in branch {BranchId} that do not match their ledger")]
    private static partial void LogDifferences(ILogger logger, int documents, int suppliers, Guid branchId);
}
