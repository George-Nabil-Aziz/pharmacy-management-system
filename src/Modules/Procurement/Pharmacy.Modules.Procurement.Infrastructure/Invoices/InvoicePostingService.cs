using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>
/// Posts a supplier invoice to the ledger and cancels it (US-05-14, US-05-15). Each is one transaction that runs at most once
/// per key. Lock order: idempotency record, invoice and supplier, receipts, receipt lines, ledger, document number. Batches are
/// never touched: a different price does not change what the stock cost (BR-05-015).
/// </summary>
public sealed class InvoicePostingService(Db db, TimeProvider clock, ISettingsReader settings, IDocumentNumbers numbers, InvoiceReader reader)
{
    private const string ApprovePermission = "procurement.supplier-invoices.approve-variance";
    private const string DocumentType = "SupplierInvoice";

    /// <summary>What the matching finds now, without changing anything.</summary>
    public async Task<Result<InvoiceMatch>> MatchAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var tolerances = await InvoiceTolerances.LoadAsync(settings, actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var invoice = await reader.LockAsync(s, actor, branchId, id);
            if (invoice is not { Status: "Draft" })
            {
                return Result<InvoiceMatch>.Failure(invoice is null ? InvoiceErrors.NotFound : InvoiceErrors.NotDraft);
            }

            var sources = await SourcesAsync(s, actor, branchId, invoice, toInvoice: false);
            return sources.IsSuccess ? Result<InvoiceMatch>.Success(InvoiceMatch.Of(invoice, sources.Value!, tolerances)) : Result<InvoiceMatch>.Failure(sources.Error!);
        }, ct);
    }

    /// <param name="ifMatch">Optional: refuses the posting when the draft was edited after the user saw it.</param>
    public async Task<Result<InvoiceView>> PostAsync(Actor actor, Guid branchId, Guid id, string? varianceReason, string? ifMatch, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var reason = Text.Clean(varianceReason);
        if (reason is not (null or { Length: >= 10 and <= 500 }))
        {
            return Result<InvoiceView>.Failure(Errors.Validation(("varianceReason", "PROCUREMENT.REASON_REQUIRED")));
        }

        var tolerances = await InvoiceTolerances.LoadAsync(settings, actor, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var invoice = await reader.LockAsync(s, actor, branchId, id);
            var refused = invoice is null ? InvoiceErrors.NotFound
                : invoice.Status != "Draft" ? InvoiceErrors.NotDraft
                : ifMatch is not null && invoice.Etag != ifMatch ? Errors.Concurrency
                : invoice.Supplier.Status != "Active" ? ReceiptErrors.SupplierInactive
                : null;
            if (refused is not null)
            {
                return Result<InvoiceView>.Failure(refused);
            }

            // Under the lock of the lines, so that two invoices cannot take the same packs.
            var sources = await SourcesAsync(s, actor, branchId, invoice!, toInvoice: true);
            if (!sources.IsSuccess)
            {
                return Result<InvoiceView>.Failure(sources.Error!);
            }

            var match = InvoiceMatch.Of(invoice!, sources.Value!, tolerances);
            if (match.HasVariance && (!actor.Can(ApprovePermission) || reason is null))
            {
                return Result<InvoiceView>.Failure(actor.Can(ApprovePermission) ? InvoiceErrors.ApprovalRequired(match) : InvoiceErrors.VarianceNotPermitted);
            }

            await SaveMatchAsync(s, actor, match);
            await InvoiceSource.MovePacksAsync(s, actor.OrganizationId, id, 1);
            var branch = actor.Branches.First(b => b.Id == branchId);
            var (now, today) = (clock.GetUtcNow(), new BusinessCalendar(clock).BusinessDateNow(branch.TimeZone));
            await SupplierLedger.LockAsync(s, actor.OrganizationId, branchId, invoice!.Supplier.Id);
            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, branch.Code, "SINV", today.Year, s.Ct);
            await SupplierLedger.AppendAsync(s, actor, new LedgerEntry(branchId, invoice.Supplier.Id, LedgerEntryType.Invoice, invoice.TotalAmount, DocumentType, id, number, today, now));
            var approved = match.HasVariance;
            await s.ExecuteAsync("""
                UPDATE procurement.supplier_invoices SET status = 'Posted', number = @number, business_date = @date, posted_at = @at, posted_by = @u, has_variance = @variance, variance_reason = @reason,
                    variance_approved_by = @approver, updated_at = @at, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("number", number), ("date", today), ("at", now), ("u", actor.UserId), ("variance", approved), ("reason", approved ? reason : null), ("approver", approved ? actor.UserId : null),
                ("o", actor.OrganizationId), ("id", id));
            if (approved)
            {
                await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_INVOICE_VARIANCE_APPROVED", DocumentType, id, after: new { number, reason, match.TotalDifference, lines = match.Lines.Where(l => l.IsFlagged) }, branchId: branchId);
            }

            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_INVOICE_POSTED", DocumentType, id, after: Summary(invoice, number), branchId: branchId);
            return Result<InvoiceView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>Takes a draft, or a posted invoice that nobody has paid, out of the accounts. Its packs can be invoiced again, and so can its number of the supplier.</summary>
    public async Task<Result<InvoiceView>> CancelAsync(Actor actor, Guid branchId, Guid id, string? reason, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var clean = Text.Clean(reason);
        if (clean is not { Length: >= 10 and <= 500 })
        {
            return Result<InvoiceView>.Failure(Errors.Validation(("reason", "PROCUREMENT.REASON_REQUIRED")));
        }

        return await db.TransactOnceAsync(request, async s =>
        {
            var invoice = await reader.LockAsync(s, actor, branchId, id);
            var refused = invoice is null ? InvoiceErrors.NotFound
                : invoice.Status == "Cancelled" ? InvoiceErrors.NotDraft
                : invoice.PaidAmount != 0 ? InvoiceErrors.HasAllocations
                : null;
            if (refused is not null)
            {
                return Result<InvoiceView>.Failure(refused);
            }

            var now = clock.GetUtcNow();
            if (invoice!.Status != "Draft")
            {
                await InvoiceSource.LockLinesAsync(s, actor.OrganizationId, invoice.Lines.Select(l => l.GoodsReceiptLineId));
                await InvoiceSource.MovePacksAsync(s, actor.OrganizationId, id, -1);
                var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
                await SupplierLedger.AppendAsync(s, actor, new LedgerEntry(branchId, invoice.Supplier.Id, LedgerEntryType.InvoiceCancellation, invoice.TotalAmount, DocumentType, id, invoice.Number, today, now));
            }

            await s.ExecuteAsync("""
                UPDATE procurement.supplier_invoices SET status = 'Cancelled', cancelled_at = @at, cancelled_by = @u, cancellation_reason = @reason, updated_at = @at, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("at", now), ("u", actor.UserId), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_INVOICE_CANCELLED", DocumentType, id, before: Summary(invoice, invoice.Number), after: new { status = "Cancelled", reason = clean }, branchId: branchId);
            return Result<InvoiceView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>The received lines, checked again: another invoice may have been posted after the draft was saved.</summary>
    private static async Task<Result<IReadOnlyDictionary<Guid, InvoiceSource>>> SourcesAsync(DbSession s, Actor actor, Guid branchId, InvoiceView invoice, bool toInvoice)
    {
        var sources = await InvoiceSource.LockAsync(s, actor.OrganizationId, branchId, invoice.Supplier.Id, invoice.Lines.Select(l => l.GoodsReceiptLineId), toInvoice);
        return InvoiceErrors.Check(invoice.Lines.Select(l => (l.GoodsReceiptLineId, l.InvoicedPacks)), sources) is { } refused
            ? Result<IReadOnlyDictionary<Guid, InvoiceSource>>.Failure(refused)
            : Result<IReadOnlyDictionary<Guid, InvoiceSource>>.Success(sources);
    }

    private static Task<int> SaveMatchAsync(DbSession s, Actor actor, InvoiceMatch match)
        => s.ExecuteAsync("""
            UPDATE procurement.supplier_invoice_lines l SET receipt_unit_cost_per_pack = m.receipt_cost, po_unit_cost_per_pack = m.order_cost, price_variance_percent = m.variance, is_flagged = m.flagged, difference = m.difference
            FROM unnest(@ids, @receiptCosts, @orderCosts, @variances, @flags, @differences) AS m (id, receipt_cost, order_cost, variance, flagged, difference)
            WHERE l.organization_id = @o AND l.id = m.id
            """, ("o", actor.OrganizationId), ("ids", match.Lines.Select(l => l.LineId).ToArray()), ("receiptCosts", match.Lines.Select(l => l.ReceiptUnitCostPerPack).ToArray()),
            ("orderCosts", match.Lines.Select(l => l.PoUnitCostPerPack).ToArray()), ("variances", match.Lines.Select(l => l.PriceVariancePercent).ToArray()), ("flags", match.Lines.Select(l => l.IsFlagged).ToArray()), ("differences", match.Lines.Select(l => l.Difference).ToArray()));

    private static object Summary(InvoiceView invoice, string? number)
        => new { number, supplierId = invoice.Supplier.Id, invoice.SupplierInvoiceNumber, lineCount = invoice.Lines.Count, invoice.TotalAmount };
}
