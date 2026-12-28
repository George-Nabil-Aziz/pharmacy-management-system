using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using static Pharmacy.IntegrationTests.CashDrawer;
using static Pharmacy.IntegrationTests.PayablesData;

namespace Pharmacy.IntegrationTests;

/// <summary>Opening balance and statement of a supplier (US-05-20).</summary>
public sealed class SupplierAccountTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private DateOnly Today { get; set; }

    private Guid Supplier { get; set; }

    private TestUser Accountant { get; set; } = null!;

    public async Task InitializeAsync()
    {
        Today = (await pharmacy.StockContextAsync()).BusinessDate;
        Supplier = await pharmacy.SupplierAsync();
        Accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
    }

    public Task DisposeAsync() => pharmacy.AssertPayablesAsync();

    private string Opening(Guid? branch = null) => $"/api/v1/branches/{branch ?? pharmacy.BranchId}/suppliers/{Supplier}/opening-balance";

    private Task<ApiResponse> OpenAsync(decimal amount, DateOnly? asOf = null, TestUser? by = null, Guid? branch = null, string? key = null)
        => (by ?? Accountant).PostAsync(Opening(branch), new { amount, asOfDate = (asOf ?? Today.AddDays(-30)).Iso(), reference = "Statement of October" }, key: key ?? NewKey());

    private async Task<ApiResponse> StatementAsync(string query = "", TestUser? by = null)
    {
        var statement = await (by ?? Accountant).GetAsync($"/api/v1/suppliers/{Supplier}/ledger?{query}");
        statement.Status.Should().Be(200, statement.Text);
        return statement;
    }

    private static List<(string Type, decimal Debit, decimal Credit, decimal Balance)> Rows(ApiResponse statement)
        => [.. statement["items"].EnumerateArray().Select(e => (e.GetProperty("type").GetString()!, e.GetProperty("debit").GetDecimal(), e.GetProperty("credit").GetDecimal(), e.GetProperty("balance").GetDecimal()))];

    [Fact] // US-05-20-AC1, TS-05-085, FR-05-049, FR-05-050
    public async Task The_statement_starts_with_the_opening_balance_and_runs_on()
    {
        (await StatementAsync())["hasEntries"].GetBoolean().Should().BeFalse();
        var opened = await OpenAsync(1250.00m);
        opened.Status.Should().Be(201, opened.Text);
        var invoice = await pharmacy.SupplierInvoiceAsync(Supplier, 342, Today.AddDays(10), Today.AddDays(-20));
        var payment = await Accountant.PostAsync(pharmacy.PaymentsUrl(), Payment(Supplier, 200, Today.AddDays(-5), (invoice, 200)), key: NewKey());

        var statement = await StatementAsync($"branchId={pharmacy.BranchId}");

        Rows(statement).Should().Equal(("OpeningBalance", 0, 1250, 1250), ("Invoice", 0, 342, 1592), ("Payment", 200, 0, 1392));
        (statement["openingBalance"].GetDecimal(), statement["totalDebit"].GetDecimal(), statement["totalCredit"].GetDecimal(), statement["closingBalance"].GetDecimal(), statement["hasEntries"].GetBoolean()).Should().Be((0m, 200m, 1592m, 1392m, true));
        statement["items"][0].GetProperty("number").GetString().Should().Be("Statement of October");
        (statement["items"][2].GetProperty("documentId").GetGuid(), statement["items"][2].GetProperty("number").GetString()).Should().Be((payment.Id, payment["number"].GetString()));

        var period = await StatementAsync($"from={Today.AddDays(-20).Iso()}&to={Today.AddDays(-6).Iso()}");
        Rows(period).Should().Equal(("Invoice", 0, 342, 1592));
        (period["openingBalance"].GetDecimal(), period["closingBalance"].GetDecimal()).Should().Be((1250m, 1592m));
        (await pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_OPENING_BALANCE_RECORDED", Supplier)).Should().Be(1);
    }

    [Fact] // US-05-20-AC2, TS-05-086, VR-05-031, SPEC-05 E-15
    public async Task An_opening_balance_comes_once_and_first()
    {
        foreach (var amount in new[] { 0m, 0.001m, 100_000_001m })
        {
            (await OpenAsync(amount)).FieldError("amount").Should().Be("PROCUREMENT.OPENING_BALANCE_INVALID");
        }

        (await OpenAsync(5, Today.AddDays(1))).FieldError("asOfDate").Should().Be("PROCUREMENT.OPENING_BALANCE_DATE_INVALID");
        (await StatementAsync())["hasEntries"].GetBoolean().Should().BeFalse("nothing was written");

        // Together with an invoice, too: whoever comes second is refused.
        var key = NewKey();
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => OpenAsync(-80)));
        answers.Count(a => a.Status == 201).Should().Be(1);
        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Status == 409 && a.Code == "PROCUREMENT.OPENING_BALANCE_EXISTS");
        Rows(await StatementAsync()).Should().Equal(("OpeningBalance", 80, 0, -80));

        // Each branch has its own; a repeated request is answered again.
        for (var i = 0; i < 2; i++) (await OpenAsync(10, by: pharmacy.Owner, branch: pharmacy.OtherBranchId, key: key)).Status.Should().Be(201);
        (await StatementAsync(by: pharmacy.Owner))["closingBalance"].GetDecimal().Should().Be(-70);

        Supplier = await pharmacy.SupplierAsync();
        (await Accountant.PostAsync(pharmacy.PaymentsUrl(), Payment(Supplier, 5, Today), key: NewKey())).Status.Should().Be(201);
        (await OpenAsync(10)).Code.Should().Be("PROCUREMENT.OPENING_BALANCE_EXISTS");
    }

    [Fact] // An opening balance already contains what was paid before its date
    public async Task A_payment_cannot_be_dated_before_the_opening_balance()
    {
        await OpenAsync(500, Today.AddDays(-10));
        (await Accountant.PostAsync(pharmacy.PaymentsUrl(), Payment(Supplier, 5, Today.AddDays(-11)), key: NewKey())).FieldError("paymentDate").Should().Be("PROCUREMENT.PAYMENT_DATE_INVALID");
        (await Accountant.PostAsync(pharmacy.PaymentsUrl(), Payment(Supplier, 5, Today.AddDays(-10)), key: NewKey())).Status.Should().Be(201);
    }

    [Fact] // US-05-20-AC3, TS-05-087 (CS-07)
    public async Task Only_the_own_branches_are_in_the_statement()
    {
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        (await keeper.GetAsync($"/api/v1/suppliers/{Supplier}/ledger")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await OpenAsync(5, by: keeper)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await OpenAsync(5, branch: pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");

        await OpenAsync(100);
        await OpenAsync(900, by: pharmacy.Owner, branch: pharmacy.OtherBranchId);
        var denied = await Accountant.GetAsync($"/api/v1/suppliers/{Supplier}/ledger?branchId={pharmacy.OtherBranchId}");
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
        (await Accountant.GetAsync($"/api/v1/suppliers/{Supplier}/ledger?branchId={Guid.NewGuid()}")).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
        (await StatementAsync())["closingBalance"].GetDecimal().Should().Be(100);
        (await StatementAsync(by: pharmacy.Owner))["closingBalance"].GetDecimal().Should().Be(1000);
        (await Accountant.GetAsync($"/api/v1/suppliers/{Guid.NewGuid()}/ledger")).Status.Should().Be(404);
    }

    [Fact] // FR-05-050: pages continue the balance, also with entries of one day and entries dated back in the meantime
    public async Task Pages_of_the_statement_continue_the_running_balance()
    {
        for (var i = 1; i <= 7; i++) await pharmacy.SupplierInvoiceAsync(Supplier, i, Today, Today.AddDays(i < 3 ? -2 : -1));
        var (rows, cursor) = (new List<decimal>(), "");
        do
        {
            var page = await StatementAsync($"from={Today.AddDays(-2).Iso()}&limit=3&cursor={cursor}");
            rows.AddRange(Rows(page).Select(r => r.Balance));
            cursor = page["nextCursor"].ValueKind == JsonValueKind.Null ? null : page["nextCursor"].GetString();
        }
        while (cursor is not null);

        rows.Should().Equal(1, 3, 6, 10, 15, 21, 28);
        foreach (var wrong in new[] { "x", "20261101", "20261399-1", "20261101--1" })
        {
            (await Accountant.GetAsync($"/api/v1/suppliers/{Supplier}/ledger?cursor={wrong}")).FieldError("cursor").Should().Be("COMMON.CURSOR_INVALID");
        }

        (await Accountant.GetAsync($"/api/v1/suppliers/{Supplier}/ledger?limit=201")).FieldError("limit").Should().Be("COMMON.OUT_OF_RANGE");
    }

    [Fact] // SPEC-05 §5.2: reports.export
    public async Task The_statement_is_a_file_for_those_who_may_export()
    {
        await OpenAsync(100);
        await pharmacy.DebitNoteAsync(Supplier, 30, Today);
        var url = $"/api/v1/suppliers/{Supplier}/ledger?format=csv&from={Today.AddDays(-29).Iso()}&lang=en";
        var file = await Accountant.GetAsync(url);

        file.Status.Should().Be(200, file.Text);
        Csv.Parse(file.Text.TrimStart('\uFEFF'))!.Select(l => string.Join('|', l)).Should().Equal(
            "Date|Type|Document number|Branch|Debit (we owe less)|Credit (we owe more)|Balance owed to the supplier",
            $"{Today.AddDays(-29).Iso()}|Balance before the period|||||100.00", $"{Today.Iso()}|Return to the supplier|SRT-1|الفرع الرئيسي|30.00|0.00|70.00", "|Balance after the period|||30.00|0.00|70.00");
        (await pharmacy.AuditCountAsync("FINANCE.REPORT_EXPORTED", Supplier)).Should().Be(1);
        // Every role that sees the accounts may export today, so the refusal is asked of the service.
        var without = pharmacy.OwnerActor() with { Permissions = new HashSet<string> { "procurement.supplier-ledger.read" } };
        var refused = await pharmacy.Factory.Services.GetRequiredService<SupplierStatement>().ExportAsync(without, Supplier, new StatementFilter(null, null, null, null, null), false, CancellationToken.None);
        refused.Error!.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await Accountant.GetAsync(url.Replace("csv", "xlsx", StringComparison.Ordinal))).FieldError("format").Should().Be("REPORTS.UNSUPPORTED_FORMAT");
    }
}
