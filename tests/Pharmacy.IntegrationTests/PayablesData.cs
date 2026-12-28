using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Posted supplier invoices and debit notes for the tests of payments, accounts and aging. They are written directly, with
/// their ledger entry, because those tests are not about posting them.
/// </summary>
internal static class PayablesData
{
    public static string PaymentsUrl(this TestPharmacy pharmacy, Guid? branch = null) => $"/api/v1/branches/{branch ?? pharmacy.BranchId}/supplier-payments";

    public static async Task<Guid> SupplierAsync(this TestPharmacy pharmacy)
        => (await pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = $"Supplier {Guid.NewGuid():N}" })).Id;

    /// <param name="posted">Business date of the posting; the invoice date is the same unless the invoice is due earlier.</param>
    public static async Task<Guid> SupplierInvoiceAsync(this TestPharmacy pharmacy, Guid supplier, decimal total, DateOnly due, DateOnly posted, Guid? branch = null)
    {
        var id = Guid.CreateVersion7();
        var number = $"SINV-{id:N}";
        await pharmacy.LedgerAsync(async (s, actor) =>
        {
            await s.ExecuteAsync("""
                INSERT INTO procurement.supplier_invoices (id, organization_id, branch_id, supplier_id, status, number, supplier_invoice_number, invoice_date, due_date, supplier_stated_total, subtotal_net, tax_amount, total_amount,
                    business_date, posted_at, posted_by, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @o, @b, @supplier, 'Posted', @number, @number, @invoiced, @due, @total, @total, 0, @total, @posted, now(), @u, now(), @u, now(), @u)
                """, ("id", id), ("o", pharmacy.OrganizationId), ("b", branch ?? pharmacy.BranchId), ("supplier", supplier), ("number", number), ("invoiced", due < posted ? due : posted), ("due", due), ("total", total), ("posted", posted),
                ("u", pharmacy.OwnerId));
            await SupplierLedger.AppendAsync(s, actor, new(branch ?? pharmacy.BranchId, supplier, LedgerEntryType.Invoice, total, "SupplierInvoice", id, number, posted, DateTimeOffset.UtcNow));
        });
        return id;
    }

    public static Task CancelSupplierInvoiceAsync(this TestPharmacy pharmacy, Guid supplier, Guid invoice, decimal total, DateOnly date, Guid? branch = null)
        => pharmacy.LedgerAsync(async (s, actor) =>
        {
            await s.ExecuteAsync("UPDATE procurement.supplier_invoices SET status = 'Cancelled', cancelled_at = now(), cancelled_by = @u, cancellation_reason = 'Typed twice by mistake' WHERE id = @id", ("id", invoice), ("u", pharmacy.OwnerId));
            await SupplierLedger.AppendAsync(s, actor, new(branch ?? pharmacy.BranchId, supplier, LedgerEntryType.InvoiceCancellation, total, "SupplierInvoice", invoice, "SINV", date, DateTimeOffset.UtcNow));
        });

    public static Task DebitNoteAsync(this TestPharmacy pharmacy, Guid supplier, decimal amount, DateOnly date, Guid? branch = null)
        => pharmacy.LedgerAsync((s, actor) => SupplierLedger.AppendAsync(s, actor, new(branch ?? pharmacy.BranchId, supplier, LedgerEntryType.DebitNote, amount, "SupplierReturn", Guid.CreateVersion7(), "SRT-1", date, DateTimeOffset.UtcNow)));

    private static async Task LedgerAsync(this TestPharmacy pharmacy, Func<DbSession, Actor, Task> write)
    {
        var actor = new Actor(pharmacy.OwnerId, pharmacy.OrganizationId, Guid.NewGuid(), "Test", new HashSet<string>(), new HashSet<string>(), true, [], false, "test");
        var result = await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await write(s, actor);
            return Result.Success();
        });
        result.IsSuccess.Should().BeTrue();
    }

    public static async Task<(string Status, decimal Paid, decimal Outstanding)> SupplierInvoiceStateAsync(this TestPharmacy pharmacy, Guid invoice)
    {
        await using var s = await pharmacy.Factory.Services.GetRequiredService<Db>().OpenAsync();
        return (await s.QueryAsync("SELECT status, paid_amount, outstanding_amount FROM procurement.supplier_invoices WHERE id = @id", r => (r.GetString(0), r.GetDecimal(1), r.GetDecimal(2)), ("id", invoice))).Single();
    }

    /// <summary>A cash payment of today unless said otherwise.</summary>
    public static object Payment(Guid supplier, decimal amount, DateOnly date, params (Guid Invoice, decimal Amount)[] allocations)
        => new { supplierId = supplier, paymentDate = date.Iso(), method = "Cash", amount, allocations = Allocations(allocations) };

    public static object[] Allocations(params (Guid Invoice, decimal Amount)[] allocations) => [.. allocations.Select(a => new { supplierInvoiceId = a.Invoice, amount = a.Amount })];

    /// <summary>Every invoice and payment holds the sum of its allocations and has its entries in the ledger.</summary>
    public static async Task AssertPayablesAsync(this TestPharmacy pharmacy)
    {
        await using var s = await pharmacy.Factory.Services.GetRequiredService<Db>().OpenAsync();
        (await s.QueryAsync("""
            SELECT 'invoice ' || i.id FROM procurement.supplier_invoices i WHERE i.paid_amount <> COALESCE((SELECT sum(a.amount) FROM procurement.supplier_payment_allocations a WHERE a.supplier_invoice_id = i.id), 0)
            UNION ALL
            SELECT 'payment ' || p.id FROM procurement.supplier_payments p WHERE p.allocated_amount <> COALESCE((SELECT sum(a.amount) FROM procurement.supplier_payment_allocations a WHERE a.supplier_payment_id = p.id), 0)
                OR (SELECT COALESCE(sum(debit - credit), 0) FROM procurement.supplier_ledger_entries e WHERE e.source_document_id = p.id) <> CASE WHEN p.reversed_at IS NULL THEN p.amount ELSE 0 END
            """, r => r.GetString(0))).Should().BeEmpty();
    }
}
