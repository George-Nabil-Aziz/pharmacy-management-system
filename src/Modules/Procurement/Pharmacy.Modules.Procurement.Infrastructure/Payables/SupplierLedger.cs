using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payables;

public enum LedgerEntryType
{
    OpeningBalance,
    Invoice,
    InvoiceCancellation,
    Payment,
    PaymentReversal,
    DebitNote,
}

/// <param name="Amount">Never negative, except for an opening balance when the supplier owes the pharmacy.</param>
/// <param name="DocumentId">Null only for an opening balance.</param>
/// <param name="Number">Number of the document, or the typed reference of an opening balance.</param>
public sealed record LedgerEntry(Guid BranchId, Guid SupplierId, LedgerEntryType Type, decimal Amount, string? DocumentType, Guid? DocumentId, string? Number, DateOnly BusinessDate, DateTimeOffset At);

/// <summary>
/// What the pharmacy owes each supplier in each branch (FR-05-049, FR-05-050, BR-05-022, BR-05-025). A credit raises it, a debit
/// lowers it. Entries are never changed: a mistake is corrected with the opposite entry.
/// </summary>
public static class SupplierLedger
{
    /// <summary>
    /// Entries of one supplier in one branch are written one after the other until the transaction ends. Lock the own document
    /// rows and the stock before, and take the document number after.
    /// </summary>
    public static Task LockAsync(DbSession s, Guid organizationId, Guid branchId, Guid supplierId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('supplier-ledger/' || @o || '/' || @b || '/' || @supplier, 0))", ("o", organizationId), ("b", branchId), ("supplier", supplierId));
    }

    public static async Task AppendAsync(DbSession s, Actor actor, LedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Amount < 0 && entry.Type != LedgerEntryType.OpeningBalance)
        {
            throw new ArgumentOutOfRangeException(nameof(entry), entry.Amount, "The type of the entry says whether it is a debit or a credit.");
        }

        var credit = entry.Type is LedgerEntryType.Invoice or LedgerEntryType.PaymentReversal || (entry.Type == LedgerEntryType.OpeningBalance && entry.Amount > 0);
        await LockAsync(s, actor.OrganizationId, entry.BranchId, entry.SupplierId);
        await s.ExecuteAsync("""
            INSERT INTO procurement.supplier_ledger_entries (id, organization_id, branch_id, supplier_id, entry_type, debit, credit, source_document_type, source_document_id, document_number, business_date, occurred_at, user_id)
            VALUES (@id, @o, @b, @supplier, @type, @debit, @credit, @docType, @doc, @number, @date, @at, @u)
            """, ("id", Guid.CreateVersion7()), ("o", actor.OrganizationId), ("b", entry.BranchId), ("supplier", entry.SupplierId), ("type", entry.Type.ToString()),
            ("debit", credit ? 0m : Math.Abs(entry.Amount)), ("credit", credit ? entry.Amount : 0m), ("docType", entry.DocumentType), ("doc", entry.DocumentId), ("number", entry.Number),
            ("date", entry.BusinessDate), ("at", entry.At), ("u", actor.UserId));
    }

    /// <summary>What the pharmacy owes the supplier now; negative when the supplier owes the pharmacy.</summary>
    /// <param name="branchId">Null for all branches together.</param>
    public static Task<decimal> BalanceAsync(DbSession s, Guid organizationId, Guid supplierId, Guid? branchId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.ScalarAsync<decimal>("""
            SELECT COALESCE(sum(credit - debit), 0) FROM procurement.supplier_ledger_entries
            WHERE organization_id = @o AND supplier_id = @supplier AND (@b::uuid IS NULL OR branch_id = @b)
            """, ("o", organizationId), ("supplier", supplierId), ("b", branchId));
    }
}
