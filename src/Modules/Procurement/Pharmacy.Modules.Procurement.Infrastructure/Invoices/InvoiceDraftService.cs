using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>Draft supplier invoices (US-05-13). A draft invoices nothing yet, but its receipts cannot be reversed any more (FR-05-023).</summary>
public sealed class InvoiceDraftService(Db db, TimeProvider clock, ISettingsReader settings, ICatalogQueries catalog, InvoiceReader reader)
{
    private sealed record PricedLine(InvoiceDraftLine Input, InvoiceSource Source, Guid TaxCategoryId, decimal TaxRate, InvoiceLineAmounts Amounts, LineMatch Match);

    public async Task<Result<InvoiceView>> CreateAsync(Actor actor, Guid branchId, InvoiceInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate(BusinessDate(actor, branchId));
        if (!draft.IsSuccess)
        {
            return Result<InvoiceView>.Failure(draft.Error!);
        }

        var tolerances = await InvoiceTolerances.LoadAsync(settings, actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            if (await CheckSupplierAsync(s, actor, draft.Value!.SupplierId) is { } refused)
            {
                return Result<InvoiceView>.Failure(refused);
            }

            return await SaveAsync(s, actor, branchId, Guid.CreateVersion7(), draft.Value, tolerances, """
                INSERT INTO procurement.supplier_invoices (id, organization_id, branch_id, supplier_id, status, supplier_invoice_number, invoice_date, due_date, supplier_stated_total, header_discount_amount,
                    subtotal_net, tax_amount, total_amount, notes, has_variance, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @o, @b, @supplier, 'Draft', @number, @date, @due, @stated, @discount, @net, @tax, @total, @notes, @variance, @now, @u, @now, @u)
                """);
        }, ct);
    }

    /// <summary>Replaces the header and all lines. The lines take the present tax rate of their medicine.</summary>
    public async Task<Result<InvoiceView>> UpdateAsync(Actor actor, Guid branchId, Guid id, InvoiceInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate(BusinessDate(actor, branchId));
        if (!draft.IsSuccess)
        {
            return Result<InvoiceView>.Failure(draft.Error!);
        }

        var tolerances = await InvoiceTolerances.LoadAsync(settings, actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var before = await reader.LockAsync(s, actor, branchId, id);
            var refused = before is null ? InvoiceErrors.NotFound
                : before.Status != "Draft" ? InvoiceErrors.NotDraft
                : before.Etag != ifMatch ? Errors.Concurrency
                // A draft of a supplier that was deactivated can still be corrected (SPEC-05 E-14); posting it is refused.
                : before.Supplier.Id != draft.Value!.SupplierId ? await CheckSupplierAsync(s, actor, draft.Value.SupplierId)
                : null;
            if (refused is not null)
            {
                return Result<InvoiceView>.Failure(refused);
            }

            await s.ExecuteAsync("DELETE FROM procurement.supplier_invoice_lines WHERE organization_id = @o AND supplier_invoice_id = @id", ("o", actor.OrganizationId), ("id", id));
            return await SaveAsync(s, actor, branchId, id, draft.Value!, tolerances, """
                UPDATE procurement.supplier_invoices SET supplier_id = @supplier, supplier_invoice_number = @number, invoice_date = @date, due_date = @due, supplier_stated_total = @stated,
                    header_discount_amount = @discount, subtotal_net = @net, tax_amount = @tax, total_amount = @total, notes = @notes, has_variance = @variance, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND branch_id = @b AND id = @id
                """);
        }, ct);
    }

    private DateOnly BusinessDate(Actor actor, Guid branchId) => new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);

    private static async Task<Error?> CheckSupplierAsync(DbSession s, Actor actor, Guid supplierId)
        => await SupplierService.LockActiveAsync(s, actor.OrganizationId, supplierId) switch
        {
            null => SupplierService.NotFound,
            false => ReceiptErrors.SupplierInactive,
            true => null,
        };

    /// <summary>Calculates the invoice, writes the header with <paramref name="headerSql"/> and then the lines.</summary>
    private async Task<Result<InvoiceView>> SaveAsync(DbSession s, Actor actor, Guid branchId, Guid id, InvoiceDraft draft, InvoiceTolerances tolerances, string headerSql)
    {
        var sources = await InvoiceSource.LockAsync(s, actor.OrganizationId, branchId, draft.SupplierId, draft.Lines.Select(l => l.ReceiptLineId), toInvoice: false);
        if (InvoiceErrors.Check(draft.Lines.Select(l => (l.ReceiptLineId, l.Packs)), sources) is { } refused)
        {
            return Result<InvoiceView>.Failure(refused);
        }

        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. sources.Values.Select(l => l.MedicineId).Distinct()], s.Transaction, s.Ct);
        List<PricedLine> lines = [.. draft.Lines.Select(l =>
        {
            var source = sources[l.ReceiptLineId];
            var medicine = medicines[source.MedicineId];
            return new PricedLine(l, source, medicine.TaxCategoryId, medicine.TaxRatePercent, InvoiceLineAmounts.Calculate(l.Packs, l.UnitCostPerPack, l.DiscountPercent, medicine.TaxRatePercent),
                InvoiceMatching.Line(l.UnitCostPerPack, l.DiscountPercent, source.ReceiptCostPerPack, source.ReceiptDiscountPercent, source.OrderCostPerPack, tolerances.PricePercent));
        })];
        var (net, tax) = (lines.Sum(l => l.Amounts.Net), lines.Sum(l => l.Amounts.Tax));
        if (draft.HeaderDiscountAmount > net)
        {
            return Result<InvoiceView>.Failure(Errors.Validation(("headerDiscountAmount", "PROCUREMENT.INVALID_DISCOUNT")));
        }

        var total = net - draft.HeaderDiscountAmount + tax;
        var variance = lines.Any(l => l.Match.IsFlagged) || InvoiceMatching.IsTotalFlagged(draft.SupplierStatedTotal, total, tolerances.TotalAmount);
        var due = draft.DueDate ?? draft.InvoiceDate.AddDays(await s.ScalarAsync<short>("SELECT payment_terms_days FROM procurement.suppliers WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", draft.SupplierId)));
        try
        {
            await s.ExecuteAsync(headerSql, ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("supplier", draft.SupplierId), ("number", draft.SupplierInvoiceNumber), ("date", draft.InvoiceDate), ("due", due),
                ("stated", draft.SupplierStatedTotal), ("discount", draft.HeaderDiscountAmount), ("net", net), ("tax", tax), ("total", total), ("notes", draft.Notes), ("variance", variance),
                ("now", clock.GetUtcNow()), ("u", actor.UserId));
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_supplier_invoices_supplier_number")
        {
            return Result<InvoiceView>.Failure(InvoiceErrors.NumberDuplicate);
        }

        await InsertLinesAsync(s, actor, id, lines);
        return Result<InvoiceView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
    }

    private static Task<int> InsertLinesAsync(DbSession s, Actor actor, Guid invoiceId, IReadOnlyList<PricedLine> lines)
    {
        T[] Column<T>(Func<PricedLine, T> value) => [.. lines.Select(value)];
        return s.ExecuteAsync("""
            INSERT INTO procurement.supplier_invoice_lines (id, organization_id, supplier_invoice_id, line_no, goods_receipt_line_id, medicine_id, invoiced_packs, unit_cost_per_pack, discount_percent, net_amount,
                tax_category_id, tax_rate, tax_amount, receipt_unit_cost_per_pack, po_unit_cost_per_pack, price_variance_percent, is_flagged, difference)
            SELECT l.id, @o, @invoice, l.no, l.receipt_line, l.medicine, l.packs, l.cost, l.percent, l.net, l.category, l.rate, l.tax, l.receipt_cost, l.order_cost, l.variance, l.flagged, l.difference
            FROM unnest(@ids, @receiptLines, @medicines, @packs, @costs, @percents, @nets, @categories, @rates, @taxes, @receiptCosts, @orderCosts, @variances, @flags, @differences) WITH ORDINALITY
                AS l (id, receipt_line, medicine, packs, cost, percent, net, category, rate, tax, receipt_cost, order_cost, variance, flagged, difference, no)
            """, ("o", actor.OrganizationId), ("invoice", invoiceId), ("ids", Column(_ => Guid.CreateVersion7())), ("receiptLines", Column(l => l.Source.ReceiptLineId)), ("medicines", Column(l => l.Source.MedicineId)),
            ("packs", Column(l => l.Input.Packs)), ("costs", Column(l => l.Input.UnitCostPerPack)), ("percents", Column(l => l.Input.DiscountPercent)), ("nets", Column(l => l.Amounts.Net)),
            ("categories", Column(l => l.TaxCategoryId)), ("rates", Column(l => l.TaxRate)), ("taxes", Column(l => l.Amounts.Tax)), ("receiptCosts", Column(l => l.Source.ReceiptCostPerPack)),
            ("orderCosts", Column(l => l.Source.OrderCostPerPack)), ("variances", Column(l => l.Match.VariancePercent)), ("flags", Column(l => l.Match.IsFlagged)), ("differences", Column(l => l.Match.Difference)));
    }
}
