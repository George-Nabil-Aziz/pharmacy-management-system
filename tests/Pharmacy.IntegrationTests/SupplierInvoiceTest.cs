using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Base of the supplier invoice tests.</summary>
public abstract class SupplierInvoiceTest(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    protected const string Reason = "The supplier raised the price";

    protected string Invoices { get; } = $"/api/v1/branches/{pharmacy.BranchId}/supplier-invoices";

    /// <summary>May manage invoices, but not approve a variance.</summary>
    protected TestUser Accountant { get; private set; } = null!;

    /// <summary>A medicine with 14% tax.</summary>
    protected Guid Taxed { get; private set; }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        Accountant = await Pharmacy.UserAsync(SystemRoles.Accountant);
        Taxed = await TaxedAsync(14);
    }

    protected async Task<Guid> TaxedAsync(decimal rate) => (await Pharmacy.MedicineAsync(new { packSize = 10, taxCategoryId = await Pharmacy.TaxAsync(rate) })).Id;

    /// <summary>A posted receipt with one line: 5 packs of the taxed medicine at 100.00 without a discount, unless said otherwise.</summary>
    protected Task<ApiResponse> ReceivedAsync(int paid = 5, decimal cost = 100, Guid? supplier = null, decimal discount = 0) => ReceivedLinesAsync(supplier ?? Supplier, Line(Taxed, $"B{Guid.NewGuid():N}"[..12], paid: paid, bonus: 0, cost: cost, discount: discount));

    protected async Task<ApiResponse> ReceivedLinesAsync(Guid supplier, params object[] lines)
        => Ok(await Keeper.PostAsync($"{Receipts}/{Ok(await Keeper.PostAsync(Receipts, Receipt(supplier, lines)), 201).Id}/post", key: NewKey()));

    protected static string NewKey() => Guid.NewGuid().ToString();

    protected static Guid LineId(ApiResponse receipt, int line = 0) => Lines(receipt)[line].GetProperty("id").GetGuid();

    protected static object Of(ApiResponse receipt, int packs, decimal cost = 100, decimal discount = 0, int line = 0)
        => new { goodsReceiptLineId = LineId(receipt, line), invoicedPacks = packs, unitCostPerPack = cost, discountPercent = discount };

    protected object Invoice(decimal stated, params object[] lines) => Invoice(stated, $"S-{Guid.NewGuid():N}"[..20], lines);

    protected object Invoice(decimal stated, string number, object[] lines, Guid? supplier = null, decimal headerDiscount = 0, DateOnly? date = null, DateOnly? due = null)
        => new { supplierId = supplier ?? Supplier, supplierInvoiceNumber = number, invoiceDate = Date(date ?? Today), dueDate = due is null ? null : Date(due.Value), supplierStatedTotal = stated, headerDiscountAmount = headerDiscount, lines };

    protected Task<ApiResponse> SaveAsync(object invoice, TestUser? user = null) => (user ?? Accountant).PostAsync(Invoices, invoice);

    protected async Task<ApiResponse> DraftInvoiceAsync(decimal stated, params object[] lines) => Ok(await SaveAsync(Invoice(stated, lines)), 201);

    protected Task<ApiResponse> PostInvoiceAsync(Guid invoice, TestUser? user = null, string? reason = null, string? key = null, string? ifMatch = null)
        => (user ?? Accountant).PostAsync($"{Invoices}/{invoice}/post", reason is null ? null : new { varianceReason = reason }, ifMatch, key ?? NewKey());

    protected Task<ApiResponse> CancelAsync(Guid invoice, TestUser? user = null, string? key = null, string? reason = "Entered for the wrong delivery")
        => (user ?? Accountant).PostAsync($"{Invoices}/{invoice}/cancel", new { reason }, key: key ?? NewKey());

    protected Task<ApiResponse> ReverseAsync(Guid receipt) => Manager.PostAsync($"{Receipts}/{receipt}/reverse", new { reason = "Duplicate entry of a delivery" }, key: NewKey());

    protected async Task<ApiResponse> ReadInvoiceAsync(Guid invoice) => Ok(await Accountant.GetAsync($"{Invoices}/{invoice}"));

    protected async Task<(int Packs, string? Status)> InvoicedAsync(ApiResponse receipt)
    {
        var now = await ReadAsync(receipt.Id);
        var line = Lines(now)[0];
        line.GetProperty("invoicingStatus").GetString().Should().Be(now["invoicingStatus"].GetString(), "the receipts here have one line");
        return (line.GetProperty("invoicedPaidPacks").GetInt32(), now["invoicingStatus"].GetString());
    }

    protected Task<long> LedgerCountAsync(Guid invoice) => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.supplier_ledger_entries WHERE source_document_id = @d", ("d", invoice));

    protected Task<decimal> BalanceAsync(Guid? supplier = null)
        => Pharmacy.ScalarAsync<decimal>("SELECT COALESCE(sum(credit - debit), 0) FROM procurement.supplier_ledger_entries WHERE supplier_id = @s", ("s", supplier ?? Supplier));

    protected static decimal Amount(ApiResponse invoice, string name) => invoice[name].GetDecimal();

    protected static T[] Column<T>(ApiResponse page, Func<JsonElement, T> value) => [.. page["items"].EnumerateArray().Select(value)];
}
