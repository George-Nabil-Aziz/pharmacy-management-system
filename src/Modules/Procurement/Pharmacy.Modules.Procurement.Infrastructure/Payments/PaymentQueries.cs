using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payments;

/// <param name="Number">Part of the payment number.</param>
/// <param name="WithCredit">Only payments of which something is left for invoices.</param>
/// <param name="From">First payment date.</param>
public sealed record PaymentFilter(Guid? SupplierId, string? Method, string? Status, string? Number, bool? WithCredit, DateOnly? From, DateOnly? To, int? Page, int? PageSize);

/// <summary>Without the bank reference and the cheque: they are shown only in the payment itself.</summary>
public sealed record PaymentListItem(Guid Id, string Number, string Status, ReceiptSupplier Supplier, DateOnly PaymentDate, string Method, decimal Amount, decimal UnallocatedAmount);

/// <param name="ProposedAmount">What the oldest-due-first proposal gives to this invoice.</param>
public sealed record OpenInvoiceView(Guid Id, string Number, string SupplierInvoiceNumber, DateOnly InvoiceDate, DateOnly DueDate, bool IsOverdue, decimal TotalAmount, decimal OutstandingAmount, decimal ProposedAmount);

/// <param name="Balance">What the branch owes the supplier in all; negative when the supplier owes the pharmacy.</param>
/// <param name="UnallocatedPayments">Earlier payments that were not used for invoices yet.</param>
public sealed record OpenInvoices(IReadOnlyList<OpenInvoiceView> Items, decimal TotalOutstanding, decimal ProposedTotal, decimal Balance, decimal UnallocatedPayments);

/// <summary>The payments of a branch, and what is open for a new one.</summary>
public sealed class PaymentQueries(Db db, TimeProvider clock)
{
    private const string From = """
         FROM procurement.supplier_payments p JOIN procurement.suppliers s ON s.organization_id = p.organization_id AND s.id = p.supplier_id
         WHERE p.organization_id = @o AND p.branch_id = @b
           AND (@supplier::uuid IS NULL OR p.supplier_id = @supplier)
           AND (@method::text IS NULL OR p.method = @method)
           AND (@reversed::boolean IS NULL OR (p.reversed_at IS NOT NULL) = @reversed)
           AND (@number::text IS NULL OR position(@number IN p.number) > 0)
           AND (NOT @credit OR p.unallocated_amount > 0)
           AND (@from::date IS NULL OR p.payment_date >= @from)
           AND (@to::date IS NULL OR p.payment_date <= @to)
        """;

    public async Task<Result<Page<PaymentListItem>>> ListAsync(Actor actor, Guid branchId, PaymentFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new List<(string, string)>();
        if (filter.Method is not null && !PaymentInput.IsMethod(filter.Method)) errors.Add(("method", "COMMON.INVALID_ENUM"));
        if (filter.Status is not (null or PaymentView.Recorded or PaymentView.Reversed)) errors.Add(("status", "COMMON.INVALID_ENUM"));
        if (filter.From > filter.To) errors.Add(("from", "COMMON.OUT_OF_RANGE"));
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : paging.Error) is { } invalid)
        {
            return Result<Page<PaymentListItem>>.Failure(invalid);
        }

        var number = BatchFormat.LatinDigits(filter.Number).Trim().ToUpperInvariant();
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("supplier", filter.SupplierId), ("method", filter.Method), ("reversed", filter.Status is null ? null : filter.Status == PaymentView.Reversed),
            ("number", number.Length > 0 ? number : null), ("credit", filter.WithCredit ?? false), ("from", filter.From), ("to", filter.To), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
        var items = await s.QueryAsync($"SELECT p.*, {ReceiptSupplier.Columns}{From} ORDER BY p.payment_date DESC, p.recorded_at DESC, p.id LIMIT @limit OFFSET @offset", r => new PaymentListItem(
            r.Get<Guid>("id"), r.Get<string>("number")!, r.Get<DateTimeOffset?>("reversed_at") is null ? PaymentView.Recorded : PaymentView.Reversed, ReceiptSupplier.Map(r), r.Get<DateOnly>("payment_date"),
            r.Get<string>("method")!, r.Get<decimal>("amount"), r.Get<decimal>("unallocated_amount")), parameters);
        return Result<Page<PaymentListItem>>.Success(new Page<PaymentListItem>(items, paging.Value.Number, paging.Value.Size, total));
    }

    public async Task<Result<PaymentView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
        => await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            return await PaymentView.ReadAsync(s, actor, branchId, id) is { } payment ? Result<PaymentView>.Success(payment) : Result<PaymentView>.Failure(PaymentErrors.NotFound);
        }, ct);

    /// <param name="amount">What is to be allocated; without it nothing is proposed.</param>
    public Task<Result<OpenInvoices>> OpenInvoicesAsync(Actor actor, Guid branchId, Guid supplierId, decimal? amount, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("supplier", supplierId)];
        return db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            if (!await SupplierService.ExistsAsync(s, actor.OrganizationId, supplierId))
            {
                return Result<OpenInvoices>.Failure(SupplierService.NotFound);
            }

            var open = await s.QueryAsync("""
                SELECT id, number, supplier_invoice_number, invoice_date, due_date, total_amount, outstanding_amount FROM procurement.supplier_invoices
                WHERE organization_id = @o AND branch_id = @b AND supplier_id = @supplier AND status IN ('Posted', 'PartiallyPaid') AND outstanding_amount > 0
                ORDER BY due_date, invoice_date, number
                """, r => new OpenInvoiceView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetFieldValue<DateOnly>(4), r.GetFieldValue<DateOnly>(4) < today, r.GetDecimal(5), r.GetDecimal(6), 0.00m), parameters);
            var proposed = OldestDueFirst.Allocate(amount ?? 0, open.Select(i => i.OutstandingAmount));
            return Result<OpenInvoices>.Success(new OpenInvoices(
                [.. open.Zip(proposed, (invoice, part) => invoice with { ProposedAmount = part })], open.Sum(i => i.OutstandingAmount), proposed.Sum(), await SupplierLedger.BalanceAsync(s, actor.OrganizationId, supplierId, branchId),
                await s.ScalarAsync<decimal>("SELECT COALESCE(sum(unallocated_amount), 0) FROM procurement.supplier_payments WHERE organization_id = @o AND branch_id = @b AND supplier_id = @supplier", parameters)));
        }, ct);
    }
}
