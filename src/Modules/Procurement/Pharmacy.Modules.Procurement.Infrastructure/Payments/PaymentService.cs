using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payments;

/// <summary>
/// Records payments to suppliers, allocates what is left of them, and reverses them (US-05-18, US-05-19). Each is one transaction
/// that runs at most once per key. Lock order: idempotency record, payment, invoices by id, ledger, document number.
/// </summary>
public sealed class PaymentService(Db db, IDocumentNumbers numbers, TimeProvider clock)
{
    private const string DocumentType = "SupplierPayment";

    private sealed record OpenInvoice(Guid Id, bool IsOpen, decimal Outstanding, DateOnly? BusinessDate);

    /// <param name="CountsFrom">The first date on which a report of the past shows the allocation.</param>
    private sealed record Entry(Guid InvoiceId, decimal Amount, DateOnly CountsFrom);

    public async Task<Result<PaymentView>> RecordAsync(Actor actor, Guid branchId, PaymentInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var branch = actor.Branches.First(b => b.Id == branchId);
        var today = new BusinessCalendar(clock).BusinessDateNow(branch.TimeZone);
        var valid = input.Validate(today);
        if (!valid.IsSuccess)
        {
            return Result<PaymentView>.Failure(valid.Error!);
        }

        var payment = valid.Value!;
        return await db.TransactOnceAsync(request, async s =>
        {
            if (!await SupplierService.ExistsAsync(s, actor.OrganizationId, payment.SupplierId))
            {
                return Result<PaymentView>.Failure(SupplierService.NotFound);
            }

            var checkedEntries = await CheckAsync(s, actor, branchId, payment.SupplierId, payment.Allocations, payment.Amount, payment.PaymentDate);
            if (!checkedEntries.IsSuccess)
            {
                return Result<PaymentView>.Failure(checkedEntries.Error!);
            }

            await SupplierLedger.LockAsync(s, actor.OrganizationId, branchId, payment.SupplierId);
            // An opening balance already contains everything that was paid before its date.
            if (await s.ScalarAsync<bool>("""
                SELECT EXISTS (SELECT 1 FROM procurement.supplier_ledger_entries WHERE organization_id = @o AND branch_id = @b AND supplier_id = @supplier AND entry_type = 'OpeningBalance' AND business_date > @date)
                """, ("o", actor.OrganizationId), ("b", branchId), ("supplier", payment.SupplierId), ("date", payment.PaymentDate)))
            {
                return Result<PaymentView>.Failure(Errors.Validation(("paymentDate", "PROCUREMENT.PAYMENT_DATE_INVALID")));
            }

            var (id, at, entries) = (Guid.CreateVersion7(), clock.GetUtcNow(), checkedEntries.Value!);
            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, branch.Code, "SPY", today.Year, s.Ct);
            await s.ExecuteAsync("""
                INSERT INTO procurement.supplier_payments (id, organization_id, branch_id, supplier_id, number, payment_date, method, amount, bank_reference, cheque_number, cheque_bank_name, cheque_due_date, notes, recorded_at, recorded_by, recorded_by_name)
                VALUES (@id, @o, @b, @supplier, @number, @date, @method, @amount, @bankReference, @chequeNumber, @chequeBank, @chequeDue, @notes, @at, @u, @name)
                """, ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("supplier", payment.SupplierId), ("number", number), ("date", payment.PaymentDate), ("method", payment.Method), ("amount", payment.Amount),
                ("bankReference", payment.BankReference), ("chequeNumber", payment.ChequeNumber), ("chequeBank", payment.ChequeBankName), ("chequeDue", payment.ChequeDueDate), ("notes", payment.Notes), ("at", at),
                ("u", actor.UserId), ("name", actor.FullName));
            await WriteAsync(s, actor, id, entries, at);
            await SupplierLedger.AppendAsync(s, actor, new(branchId, payment.SupplierId, LedgerEntryType.Payment, payment.Amount, DocumentType, id, number, payment.PaymentDate, at));
            // The bank reference and the cheque stay in the payment itself.
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_PAYMENT_CREATED", DocumentType, id,
                after: new { number, payment.SupplierId, payment.PaymentDate, payment.Method, payment.Amount, allocations = Audited(entries) }, branchId: branchId);
            return Result<PaymentView>.Success((await PaymentView.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>Uses what is left of a payment for invoices.</summary>
    public async Task<Result<PaymentView>> AllocateAsync(Actor actor, Guid branchId, Guid id, IReadOnlyList<AllocationInput?>? input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var errors = new List<(string, string)>();
        var allocations = PaymentInput.ValidateAllocations(input, errors);
        if (input is null or { Count: 0 }) errors.Add(("allocations", "COMMON.REQUIRED"));
        if (errors.Count > 0)
        {
            return Result<PaymentView>.Failure(Errors.Validation([.. errors]));
        }

        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        return await db.TransactOnceAsync(request, async s =>
        {
            var payment = await LockAsync(s, actor, branchId, id);
            if (payment is not { Status: PaymentView.Recorded })
            {
                return Result<PaymentView>.Failure(payment is null ? PaymentErrors.NotFound : PaymentErrors.AlreadyReversed);
            }

            var entries = await CheckAsync(s, actor, branchId, payment.Supplier.Id, allocations, payment.UnallocatedAmount, today);
            if (!entries.IsSuccess)
            {
                return Result<PaymentView>.Failure(entries.Error!);
            }

            await WriteAsync(s, actor, id, entries.Value!, clock.GetUtcNow());
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_PAYMENT_ALLOCATED", DocumentType, id, after: new { payment.Number, supplierId = payment.Supplier.Id, allocations = Audited(entries.Value!) }, branchId: branchId);
            return Result<PaymentView>.Success((await PaymentView.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>Takes the payment back with opposite entries: the pharmacy owes the amount again, and its invoices are open again.</summary>
    public async Task<Result<PaymentView>> ReverseAsync(Actor actor, Guid branchId, Guid id, string? reason, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var clean = Text.Clean(reason);
        if (clean is not { Length: >= 10 and <= 500 })
        {
            return Result<PaymentView>.Failure(Errors.Validation(("reason", "PROCUREMENT.REASON_REQUIRED")));
        }

        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        return await db.TransactOnceAsync(request, async s =>
        {
            var payment = await LockAsync(s, actor, branchId, id);
            if (payment is not { Status: PaymentView.Recorded })
            {
                return Result<PaymentView>.Failure(payment is null ? PaymentErrors.NotFound : PaymentErrors.AlreadyReversed);
            }

            var at = clock.GetUtcNow();
            List<Entry> back = [.. payment.Allocations.GroupBy(a => a.SupplierInvoiceId).Select(g => new Entry(g.Key, -g.Sum(a => a.Amount), today))];
            await LockInvoicesAsync(s, actor, branchId, payment.Supplier.Id, [.. back.Select(b => b.InvoiceId)]);
            await WriteAsync(s, actor, id, back, at);
            await s.ExecuteAsync("UPDATE procurement.supplier_payments SET reversed_at = @at, reversed_by = @u, reversed_by_name = @name, reversal_reason = @reason WHERE organization_id = @o AND id = @id",
                ("at", at), ("u", actor.UserId), ("name", actor.FullName), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
            await SupplierLedger.AppendAsync(s, actor, new(branchId, payment.Supplier.Id, LedgerEntryType.PaymentReversal, payment.Amount, DocumentType, id, payment.Number, today, at));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_PAYMENT_REVERSED", DocumentType, id,
                before: new { status = PaymentView.Recorded }, after: new { status = PaymentView.Reversed, payment.Number, supplierId = payment.Supplier.Id, payment.Amount, reason = clean, allocations = Audited(back) }, branchId: branchId);
            return Result<PaymentView>.Success((await PaymentView.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>Locks the payment until the transaction ends and returns it as it is then.</summary>
    private static async Task<PaymentView?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        await s.ExecuteAsync("SELECT 1 FROM procurement.supplier_payments WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return await PaymentView.ReadAsync(s, actor, branchId, id);
    }

    private static Task<List<OpenInvoice>> LockInvoicesAsync(DbSession s, Actor actor, Guid branchId, Guid supplierId, Guid[] ids)
        => s.QueryAsync("""
            SELECT id, status IN ('Posted', 'PartiallyPaid') AS is_open, outstanding_amount, business_date FROM procurement.supplier_invoices
            WHERE organization_id = @o AND branch_id = @b AND supplier_id = @supplier AND id = ANY(@ids) ORDER BY id FOR UPDATE
            """, r => new OpenInvoice(r.GetGuid(0), r.GetBoolean(1), r.GetDecimal(2), r.Get<DateOnly?>("business_date")),
            ("o", actor.OrganizationId), ("b", branchId), ("supplier", supplierId), ("ids", ids));

    /// <summary>Locks the invoices and checks that they and the payment have room for the allocations (VR-05-030).</summary>
    private static async Task<Result<IReadOnlyList<Entry>>> CheckAsync(DbSession s, Actor actor, Guid branchId, Guid supplierId, IReadOnlyList<Allocation> allocations, decimal available, DateOnly date)
    {
        var invoices = (await LockInvoicesAsync(s, actor, branchId, supplierId, [.. allocations.Select(a => a.InvoiceId)])).ToDictionary(i => i.Id);
        var (problems, entries) = (new List<(string, Error)>(), new List<Entry>());
        foreach (var (i, allocation) in allocations.Index())
        {
            if (!invoices.TryGetValue(allocation.InvoiceId, out var invoice) || !invoice.IsOpen || entries.Exists(e => e.InvoiceId == invoice.Id))
            {
                problems.Add(($"allocations[{i}].supplierInvoiceId", PaymentErrors.InvoiceInvalid));
                continue;
            }

            if (allocation.Amount > invoice.Outstanding)
            {
                problems.Add(($"allocations[{i}].amount", PaymentErrors.ExceedsOutstanding));
            }

            entries.Add(new Entry(invoice.Id, allocation.Amount, invoice.BusinessDate > date ? invoice.BusinessDate.Value : date));
        }

        if (allocations.Sum(a => a.Amount) > available)
        {
            problems.Add(("allocations", PaymentErrors.ExceedsPayment));
        }

        return ReceiptErrors.Combine(problems) is { } refused ? Result<IReadOnlyList<Entry>>.Failure(refused) : Result<IReadOnlyList<Entry>>.Success(entries);
    }

    /// <summary>The only place that writes allocations: payment and invoices always hold the sum of theirs. The rows must be locked.</summary>
    private static Task WriteAsync(DbSession s, Actor actor, Guid paymentId, IReadOnlyList<Entry> entries, DateTimeOffset at)
        => entries.Count == 0 ? Task.CompletedTask : s.ExecuteAsync("""
            INSERT INTO procurement.supplier_payment_allocations (id, organization_id, supplier_payment_id, supplier_invoice_id, amount, business_date, created_at, created_by)
            SELECT n.id, @o, @payment, n.invoice, n.amount, n.date, @at, @u FROM unnest(@ids, @invoices, @amounts, @dates) WITH ORDINALITY AS n (id, invoice, amount, date, position) ORDER BY n.position;
            UPDATE procurement.supplier_invoices i SET paid_amount = i.paid_amount + n.amount, updated_at = @at, updated_by = @u,
                status = CASE i.paid_amount + n.amount WHEN 0 THEN 'Posted' WHEN i.total_amount THEN 'Paid' ELSE 'PartiallyPaid' END
            FROM unnest(@invoices, @amounts) AS n (invoice, amount) WHERE i.organization_id = @o AND i.id = n.invoice;
            UPDATE procurement.supplier_payments SET allocated_amount = allocated_amount + @total WHERE organization_id = @o AND id = @payment
            """, ("o", actor.OrganizationId), ("payment", paymentId), ("at", at), ("u", actor.UserId), ("ids", entries.Select(_ => Guid.CreateVersion7()).ToArray()), ("invoices", entries.Select(e => e.InvoiceId).ToArray()),
            ("amounts", entries.Select(e => e.Amount).ToArray()), ("dates", entries.Select(e => e.CountsFrom).ToArray()), ("total", entries.Sum(e => e.Amount)));

    private static IEnumerable<object> Audited(IEnumerable<Entry> entries) => entries.Select(e => new { supplierInvoiceId = e.InvoiceId, e.Amount });
}
