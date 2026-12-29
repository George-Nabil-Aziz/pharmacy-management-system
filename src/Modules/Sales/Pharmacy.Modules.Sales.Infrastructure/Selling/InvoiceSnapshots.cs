using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="DocumentType"><c>Sale</c> or <c>SalesReturn</c>.</param>
/// <param name="DocumentStatus">Of the document now, for example <c>Voided</c>; the content stays what it was.</param>
/// <param name="EInvoiceStatus"><c>NotApplicable</c>: nothing is sent to the tax authority (REG-07).</param>
/// <param name="Content">See <see cref="InvoiceSnapshots"/>; its form is the one of <paramref name="SchemaVersion"/>.</param>
public sealed record InvoiceSnapshotView(
    Guid Id, string DocumentType, string DocumentNumber, string DocumentStatus, string EInvoiceStatus, int SchemaVersion, Guid? OriginalSnapshotId, DateTimeOffset CreatedAt, JsonElement Content);

/// <summary>
/// Stores and reads the data of an invoice or a return for a later electronic invoice (US-06-30). It is written in the transaction of the
/// document from the rows that are stored with it, and the database refuses every change. The buyer is left out on purpose: which
/// data of a patient a tax document may have is a legal question (REG-04, REG-07).
/// </summary>
public sealed class InvoiceSnapshots(Db db)
{
    /// <summary>A new form gets the next number; stored snapshots are never rewritten.</summary>
    private const int SchemaVersion = 1;

    private const string Currency = "EGP"; // the only one (SPEC-02 §8.4)

    private sealed record Line(
        int LineNumber, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, string Unit, int PackSize, string BaseUnitNameEn, string? BaseUnitNameAr, int Quantity, int QuantityBaseUnits, decimal UnitPrice,
        decimal GrossAmount, decimal LineDiscountAmount, decimal InvoiceDiscountShare, decimal NetAmount, string TaxCategoryCode, decimal TaxRatePercent, decimal TaxAmount, decimal TotalAmount);

    private sealed record ReturnLine(
        int LineNumber, int OriginalLineNumber, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, string BaseUnitNameEn, string? BaseUnitNameAr, int QuantityBaseUnits, decimal NetAmount, string TaxCategoryCode,
        decimal TaxRatePercent, decimal TaxAmount, decimal TotalAmount);

    internal static Task StoreSaleAsync(DbSession s, SaleRows rows, string invoiceNumber)
    {
        var sale = rows.Sale;
        return InsertAsync(s, sale.OrganizationId, sale.BranchId, "Sale", sale.Id, null, null, invoiceNumber, sale.CompletedAt, new
        {
            SchemaVersion,
            DocumentType = "Sale",
            DocumentNumber = invoiceNumber,
            IssuedAt = sale.CompletedAt,
            sale.BusinessDate,
            Currency,
            sale.PricesIncludeTax,
            sale.Seller,
            Lines = rows.Lines.Select(l => new Line(
                l.LineNumber, l.MedicineId, l.MedicineNameEn, l.MedicineNameAr, l.Unit, l.PackSize, l.BaseUnitNameEn, l.BaseUnitNameAr, l.Quantity, l.QuantityBaseUnits, l.UnitPrice, l.GrossAmount, l.LineDiscountAmount,
                l.InvoiceDiscountShare, l.NetAmount, l.TaxCategoryCode, l.TaxRatePercent, l.TaxAmount, l.TotalAmount)),
            Taxes = Taxes(rows.Lines.Select(l => (l.TaxCategoryCode, l.TaxRatePercent, l.NetAmount, l.TaxAmount))),
            sale.GrossAmount,
            sale.LineDiscountTotal,
            sale.InvoiceDiscountAmount,
            sale.NetAmount,
            sale.TaxAmount,
            sale.TotalAmount,
            Payments = rows.Payments.Select(p => new { p.Method, p.Amount }),
        });
    }

    /// <summary>Call it when the return has its number, its lines and its refunds.</summary>
    internal static async Task StoreReturnAsync(DbSession s, StockContext context, LockedSale sale, Guid returnId, string returnNumber)
    {
        (string, object?)[] key = [("o", context.OrganizationId), ("sale", sale.Id), ("return", returnId)];
        var lines = await s.QueryAsync("""
            SELECT n.line_number, l.line_number, l.medicine_id, l.medicine_name_en, l.medicine_name_ar, l.base_unit_name_en, l.base_unit_name_ar, n.quantity_base_units, n.refund_amount - n.tax_refund_amount,
                l.tax_category_code, l.tax_rate_percent, n.tax_refund_amount, n.refund_amount
            FROM sales.sales_return_lines n JOIN sales.sale_lines l ON l.organization_id = n.organization_id AND l.id = n.sale_line_id
            WHERE n.organization_id = @o AND n.sales_return_id = @return ORDER BY n.line_number
            """, r => new ReturnLine(r.GetInt32(0), r.GetInt32(1), r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetInt32(7), r.GetDecimal(8),
                r.GetString(9), r.GetDecimal(10), r.GetDecimal(11), r.GetDecimal(12)), key);
        var refunds = await s.QueryAsync("SELECT method, amount FROM sales.refunds WHERE organization_id = @o AND sales_return_id = @return ORDER BY sequence", r => new { Method = r.GetString(0), Amount = r.GetDecimal(1) }, key);
        var (seller, pricesIncludeTax) = (await s.QueryAsync("SELECT seller::text, prices_include_tax FROM sales.sales WHERE organization_id = @o AND id = @sale",
            r => (JsonSerializer.Deserialize<SellerProfile>(r.GetString(0), SaleRows.Json)!, r.GetBoolean(1)), key)).Single();
        var original = await s.ScalarAsync<Guid?>("SELECT id FROM sales.invoice_snapshots WHERE organization_id = @o AND sale_id = @sale AND document_type = 'Sale'", key);
        await InsertAsync(s, context.OrganizationId, context.BranchId, "SalesReturn", sale.Id, returnId, original, returnNumber, context.At, new
        {
            SchemaVersion,
            DocumentType = "SalesReturn",
            DocumentNumber = returnNumber,
            IssuedAt = context.At,
            context.BusinessDate,
            Currency,
            PricesIncludeTax = pricesIncludeTax,
            Seller = seller,
            Original = new { DocumentNumber = sale.InvoiceNumber, SnapshotId = original },
            Lines = lines,
            Taxes = Taxes(lines.Select(l => (l.TaxCategoryCode, l.TaxRatePercent, l.NetAmount, l.TaxAmount))),
            NetAmount = lines.Sum(l => l.NetAmount),
            TaxAmount = lines.Sum(l => l.TaxAmount),
            TotalAmount = lines.Sum(l => l.TotalAmount),
            Refunds = refunds,
        });
    }

    public Task<Result<InvoiceSnapshotView>> OfSaleAsync(Actor actor, Guid branchId, Guid saleId, CancellationToken ct)
        => FindAsync(actor, branchId, "n.sale_id = @id AND n.document_type = 'Sale'", saleId, ct);

    public Task<Result<InvoiceSnapshotView>> OfReturnAsync(Actor actor, Guid branchId, Guid returnId, CancellationToken ct)
        => FindAsync(actor, branchId, "n.sales_return_id = @id", returnId, ct);

    /// <param name="which">Constant SQL.</param>
    private async Task<Result<InvoiceSnapshotView>> FindAsync(Actor actor, Guid branchId, string which, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var found = await s.FirstAsync($"""
            SELECT n.id, n.document_type, n.document_number, COALESCE(t.status, d.status), n.e_invoice_status, n.schema_version, n.original_snapshot_id, n.created_at, n.content::text
            FROM sales.invoice_snapshots n JOIN sales.sales d ON d.organization_id = n.organization_id AND d.id = n.sale_id LEFT JOIN sales.sales_returns t ON t.organization_id = n.organization_id AND t.id = n.sales_return_id
            WHERE n.organization_id = @o AND n.branch_id = @b AND {which}
            """, r => new InvoiceSnapshotView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.Get<Guid?>("original_snapshot_id"), r.GetFieldValue<DateTimeOffset>(7),
                JsonSerializer.Deserialize<JsonElement>(r.GetString(8))), ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return found is null ? Result<InvoiceSnapshotView>.Failure(SalesErrors.SnapshotNotFound) : Result<InvoiceSnapshotView>.Success(found);
    }

    private static IEnumerable<object> Taxes(IEnumerable<(string Category, decimal Rate, decimal Net, decimal Tax)> lines)
        => lines.GroupBy(l => (l.Category, l.Rate)).OrderBy(g => g.Key.Category, StringComparer.Ordinal).ThenBy(g => g.Key.Rate)
            .Select(g => new { TaxCategoryCode = g.Key.Category, TaxRatePercent = g.Key.Rate, NetAmount = g.Sum(l => l.Net), TaxAmount = g.Sum(l => l.Tax) });

    private static Task<int> InsertAsync(DbSession s, Guid organizationId, Guid branchId, string type, Guid saleId, Guid? returnId, Guid? originalId, string number, DateTimeOffset at, object content)
        => s.ExecuteAsync("""
            INSERT INTO sales.invoice_snapshots (id, organization_id, branch_id, document_type, sale_id, sales_return_id, original_snapshot_id, document_number, schema_version, content, created_at)
            VALUES (@id, @o, @b, @type, @sale, @return, @original, @number, @version, @content::jsonb, @at)
            """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("b", branchId), ("type", type), ("sale", saleId), ("return", returnId), ("original", originalId), ("number", number), ("version", SchemaVersion),
            ("content", JsonSerializer.Serialize(content, JsonSerializerOptions.Web)), ("at", at));
}
