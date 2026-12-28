using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payments;

/// <param name="Amount">Negative when the reversal of the payment took it back.</param>
public sealed record AllocationView(Guid Id, Guid SupplierInvoiceId, string? InvoiceNumber, string SupplierInvoiceNumber, DateOnly DueDate, decimal Amount, DateTimeOffset CreatedAt)
{
    internal const string Select = """
        SELECT a.id, a.supplier_invoice_id, i.number, i.supplier_invoice_number, i.due_date, a.amount, a.created_at
        FROM procurement.supplier_payment_allocations a JOIN procurement.supplier_invoices i ON i.organization_id = a.organization_id AND i.id = a.supplier_invoice_id
        WHERE a.organization_id = @o AND a.supplier_payment_id = @id ORDER BY a.seq
        """;

    internal static AllocationView Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<Guid>("supplier_invoice_id"), r.Get<string>("number"), r.Get<string>("supplier_invoice_number")!, r.Get<DateOnly>("due_date"), r.Get<decimal>("amount"), r.Get<DateTimeOffset>("created_at"));
}

/// <summary>A payment to a supplier with everything it paid.</summary>
/// <param name="Status"><c>Recorded</c> or <c>Reversed</c>.</param>
/// <param name="UnallocatedAmount">Credit with the supplier that no invoice used yet; 0 after a reversal.</param>
public sealed record PaymentView(
    Guid Id, string Number, string Status, ReceiptSupplier Supplier, DateOnly PaymentDate, string Method, decimal Amount, decimal AllocatedAmount, decimal UnallocatedAmount, string? BankReference,
    string? ChequeNumber, string? ChequeBankName, DateOnly? ChequeDueDate, string? Notes, DateTimeOffset RecordedAt, string RecordedByName, DateTimeOffset? ReversedAt, string? ReversedByName, string? ReversalReason,
    IReadOnlyList<AllocationView> Allocations)
{
    internal const string Recorded = "Recorded";
    internal const string Reversed = "Reversed";

    private const string Select = $"""
        SELECT p.*, {ReceiptSupplier.Columns} FROM procurement.supplier_payments p JOIN procurement.suppliers s ON s.organization_id = p.organization_id AND s.id = p.supplier_id
        WHERE p.organization_id = @o AND p.branch_id = @b AND p.id = @id
        """;

    /// <summary>The payment, or null when the branch has no such payment.</summary>
    internal static async Task<PaymentView?> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("id", id)];
        var payment = await s.FirstAsync(Select, r => new PaymentView(
            r.Get<Guid>("id"), r.Get<string>("number")!, r.Get<DateTimeOffset?>("reversed_at") is null ? Recorded : Reversed, ReceiptSupplier.Map(r), r.Get<DateOnly>("payment_date"), r.Get<string>("method")!,
            r.Get<decimal>("amount"), r.Get<decimal>("allocated_amount"), r.Get<decimal>("unallocated_amount"), r.Get<string>("bank_reference"), r.Get<string>("cheque_number"), r.Get<string>("cheque_bank_name"),
            r.Get<DateOnly?>("cheque_due_date"), r.Get<string>("notes"), r.Get<DateTimeOffset>("recorded_at"), r.Get<string>("recorded_by_name")!, r.Get<DateTimeOffset?>("reversed_at"),
            r.Get<string>("reversed_by_name"), r.Get<string>("reversal_reason"), []), parameters);
        return payment is null ? null : payment with { Allocations = await s.QueryAsync(AllocationView.Select, AllocationView.Map, parameters) };
    }
}
