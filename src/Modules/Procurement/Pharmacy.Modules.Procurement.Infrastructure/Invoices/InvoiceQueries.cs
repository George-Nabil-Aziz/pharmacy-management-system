using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <param name="Number">Part of our number or of the number of the supplier.</param>
/// <param name="GoodsReceiptId">Invoices with a line of this receipt.</param>
/// <param name="From">First invoice date.</param>
public sealed record InvoiceFilter(string? Status, Guid? SupplierId, string? Number, Guid? GoodsReceiptId, DateOnly? From, DateOnly? To, int? Page, int? PageSize);

/// <param name="IsOverdue">Something is still owed after the due date.</param>
public sealed record InvoiceListItem(
    Guid Id, string Status, string? Number, ReceiptSupplier Supplier, string SupplierInvoiceNumber, DateOnly InvoiceDate, DateOnly DueDate, bool IsOverdue, decimal TotalAmount, decimal OutstandingAmount, bool HasVariance,
    int LineCount);

/// <summary>A received line with packs that no posted invoice contains. <c>Id</c> is that of the receipt line.</summary>
public sealed record UninvoicedLine(
    Guid Id, Guid ReceiptId, string ReceiptNumber, DateOnly ReceiptDate, string? SupplierDeliveryNoteNumber, string? SupplierInvoiceReference, ReceiptMedicine Medicine, string BatchNumber, int PaidPacks,
    int RemainingPacks, decimal UnitCostPerPack, decimal DiscountPercent, decimal TaxRate);

/// <param name="TotalCount">May be more than the lines given, which are as many as fit in one invoice.</param>
public sealed record UninvoicedLines(IReadOnlyList<UninvoicedLine> Items, long TotalCount);

/// <summary>The supplier invoices of a branch: drafts first, then the newest invoice date; and what can still be invoiced (FR-05-038).</summary>
public sealed class InvoiceQueries(Db db, TimeProvider clock, ICatalogQueries catalog)
{
    private const string From = """
         FROM procurement.supplier_invoices v JOIN procurement.suppliers s ON s.organization_id = v.organization_id AND s.id = v.supplier_id
         WHERE v.organization_id = @o AND v.branch_id = @b
           AND (@status::text IS NULL OR v.status = @status)
           AND (@supplier::uuid IS NULL OR v.supplier_id = @supplier)
           AND (@number::text IS NULL OR position(@number IN v.number) > 0 OR position(@number IN upper(v.supplier_invoice_number)) > 0)
           AND (@from::date IS NULL OR v.invoice_date >= @from)
           AND (@to::date IS NULL OR v.invoice_date <= @to)
           AND (@receipt::uuid IS NULL OR EXISTS (
               SELECT 1 FROM procurement.supplier_invoice_lines i JOIN procurement.goods_receipt_lines l ON l.organization_id = i.organization_id AND l.id = i.goods_receipt_line_id
               WHERE i.organization_id = @o AND i.supplier_invoice_id = v.id AND l.goods_receipt_id = @receipt))
        """;

    private const string FromUninvoiced = """
         FROM procurement.goods_receipt_lines l JOIN procurement.goods_receipts r ON r.organization_id = l.organization_id AND r.id = l.goods_receipt_id
         WHERE r.organization_id = @o AND r.branch_id = @b AND r.supplier_id = @supplier AND r.status = 'Posted' AND l.invoiced_paid_packs < l.paid_packs
           AND (@receipt::uuid IS NULL OR r.id = @receipt)
        """;

    public async Task<Result<Page<InvoiceListItem>>> ListAsync(Actor actor, Guid branchId, InvoiceFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new List<(string, string)>();
        if (filter.Status is not (null or "Draft" or "Posted" or "PartiallyPaid" or "Paid" or "Cancelled")) errors.Add(("status", "COMMON.INVALID_ENUM"));
        if (filter.From > filter.To) errors.Add(("from", "COMMON.OUT_OF_RANGE"));
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : paging.Error) is { } invalid)
        {
            return Result<Page<InvoiceListItem>>.Failure(invalid);
        }

        var number = BatchFormat.LatinDigits(filter.Number).Trim().ToUpperInvariant();
        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("status", filter.Status), ("supplier", filter.SupplierId), ("number", number.Length > 0 ? number : null), ("from", filter.From), ("to", filter.To),
            ("receipt", filter.GoodsReceiptId), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
        var items = await s.QueryAsync($"""
            SELECT v.*, {ReceiptSupplier.Columns}, (SELECT count(*)::integer FROM procurement.supplier_invoice_lines i WHERE i.supplier_invoice_id = v.id) AS line_count
            {From} ORDER BY v.status = 'Draft' DESC, v.invoice_date DESC, v.created_at DESC, v.id LIMIT @limit OFFSET @offset
            """, r => Map(r, today), parameters);
        return Result<Page<InvoiceListItem>>.Success(new Page<InvoiceListItem>(items, paging.Value.Number, paging.Value.Size, total));
    }

    /// <summary>What a new invoice of the supplier can contain, the newest receipt first: receipts from before this feature may never be invoiced.</summary>
    public Task<Result<UninvoicedLines>> UninvoicedAsync(Actor actor, Guid branchId, Guid supplierId, Guid? receiptId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("supplier", supplierId), ("receipt", receiptId)];
            if (!await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM procurement.suppliers WHERE organization_id = @o AND id = @supplier)", parameters))
            {
                return Result<UninvoicedLines>.Failure(SupplierService.NotFound);
            }

            var total = await s.ScalarAsync<long>("SELECT count(*)" + FromUninvoiced, parameters);
            var medicineIds = await s.QueryAsync("SELECT DISTINCT l.medicine_id" + FromUninvoiced, r => r.GetGuid(0), parameters);
            var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, medicineIds, s.Transaction, s.Ct);
            var lines = await s.QueryAsync("SELECT l.*, r.number, r.business_date, r.supplier_delivery_note_number, r.supplier_invoice_reference" + FromUninvoiced + " ORDER BY r.business_date DESC, r.posted_at DESC, r.id, l.line_no LIMIT 500",
                r => Map(r, medicines[r.Get<Guid>("medicine_id")]), parameters);
            return Result<UninvoicedLines>.Success(new UninvoicedLines(lines, total));
        }, ct);
    }

    private static InvoiceListItem Map(NpgsqlDataReader r, DateOnly today) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number"), ReceiptSupplier.Map(r), r.Get<string>("supplier_invoice_number")!, r.Get<DateOnly>("invoice_date"), r.Get<DateOnly>("due_date"),
        r.Get<decimal>("outstanding_amount") > 0 && r.Get<DateOnly>("due_date") < today, r.Get<decimal>("total_amount"), r.Get<decimal>("outstanding_amount"), r.Get<bool>("has_variance"), r.Get<int>("line_count"));

    private static UninvoicedLine Map(NpgsqlDataReader r, CatalogMedicine medicine) => new(
        r.Get<Guid>("id"), r.Get<Guid>("goods_receipt_id"), r.Get<string>("number")!, r.Get<DateOnly>("business_date"), r.Get<string>("supplier_delivery_note_number"), r.Get<string>("supplier_invoice_reference"),
        ReceiptMedicine.Of(medicine), r.Get<string>("batch_number")!, r.Get<int>("paid_packs"), r.Get<int>("paid_packs") - r.Get<int>("invoiced_paid_packs"), r.Get<decimal>("unit_cost_per_pack"),
        r.Get<decimal>("discount_percent"), medicine.TaxRatePercent);
}
