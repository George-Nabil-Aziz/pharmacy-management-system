using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using static Pharmacy.IntegrationTests.CashDrawer;
using static Pharmacy.IntegrationTests.PayablesData;

namespace Pharmacy.IntegrationTests;

/// <summary>Payments to suppliers: recording, allocation, reversal (US-05-18, US-05-19).</summary>
public sealed class SupplierPaymentTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private string Payments { get; } = pharmacy.PaymentsUrl();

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

    private Task<Guid> InvoiceAsync(decimal total, int dueIn = 30, Guid? supplier = null, Guid? branch = null) => pharmacy.SupplierInvoiceAsync(supplier ?? Supplier, total, Today.AddDays(dueIn), Today, branch);

    private static ApiResponse Ok(ApiResponse response, int status = 200)
    {
        response.Status.Should().Be(status, response.Text);
        return response;
    }

    private async Task<ApiResponse> PaidAsync(decimal amount, params (Guid, decimal)[] allocations) => Ok(await Accountant.PostAsync(Payments, Payment(Supplier, amount, Today, allocations), key: NewKey()), 201);

    private Task<ApiResponse> AllocateAsync(Guid payment, string? key = null, params (Guid, decimal)[] allocations) => Accountant.PostAsync($"{Payments}/{payment}/allocations", new { allocations = Allocations(allocations) }, key: key ?? NewKey());

    private Task<ApiResponse> ReverseAsync(Guid payment, string? key = null, string reason = "The cheque was refused") => pharmacy.Owner.PostAsync($"{Payments}/{payment}/reverse", new { reason }, key: key ?? NewKey());

    private async Task<decimal> BalanceAsync() => (await Accountant.GetAsync($"/api/v1/suppliers/{Supplier}/ledger?branchId={pharmacy.BranchId}"))["closingBalance"].GetDecimal();

    [Fact] // US-05-18-AC1, TS-05-077, FR-05-045, FR-05-046
    public async Task A_payment_pays_the_invoices_that_were_due_first()
    {
        var second = await InvoiceAsync(300, dueIn: 20);
        var first = await InvoiceAsync(500, dueIn: -3);

        var open = Ok(await Accountant.GetAsync($"/api/v1/branches/{pharmacy.BranchId}/suppliers/{Supplier}/open-invoices?amount=600"));
        open["items"].EnumerateArray().Select(i => (i.GetProperty("id").GetGuid(), i.GetProperty("outstandingAmount").GetDecimal(), i.GetProperty("proposedAmount").GetDecimal(), i.GetProperty("isOverdue").GetBoolean()))
            .Should().Equal((first, 500, 500, true), (second, 300, 100, false));
        (open["totalOutstanding"].GetDecimal(), open["proposedTotal"].GetDecimal(), open["balance"].GetDecimal(), open["unallocatedPayments"].GetDecimal()).Should().Be((800m, 600m, 800m, 0m));

        var body = new
        {
            supplierId = Supplier, paymentDate = Today.Iso(), method = "BankTransfer", amount = 600.00m, bankReference = " TR-44 ", notes = "November", chequeNumber = "ignored",
            allocations = open["items"].EnumerateArray().Select(i => new { supplierInvoiceId = i.GetProperty("id").GetGuid(), amount = i.GetProperty("proposedAmount").GetDecimal() }),
        };
        var payment = Ok(await Accountant.PostAsync(Payments, body, key: NewKey()), 201);

        payment["number"].GetString().Should().MatchRegex($"^CAI01-SPY-{Today.Year}-\\d{{6}}$");
        (payment["status"].GetString(), payment["amount"].GetDecimal(), payment["allocatedAmount"].GetDecimal(), payment["unallocatedAmount"].GetDecimal()).Should().Be(("Recorded", 600m, 600m, 0m));
        (payment["bankReference"].GetString(), payment["chequeNumber"].ValueKind, payment["recordedByName"].GetString()).Should().Be(("TR-44", JsonValueKind.Null, "Test ACCOUNTANT"));
        (await pharmacy.SupplierInvoiceStateAsync(first)).Should().Be(("Paid", 500m, 0m));
        (await pharmacy.SupplierInvoiceStateAsync(second)).Should().Be(("PartiallyPaid", 100m, 200m));
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(entry_type || ' ' || debit || ' ' || document_number, ',') FROM procurement.supplier_ledger_entries WHERE source_document_id = @p", ("p", payment.Id)))
            .Should().Be($"Payment 600.00 {payment["number"].GetString()}");
        (await BalanceAsync()).Should().Be(200);

        (await Accountant.GetAsync($"{Payments}/{payment.Id}")).Text.Should().Be(payment.Text);
        var audit = await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'PROCUREMENT.SUPPLIER_PAYMENT_CREATED' AND entity_id = @p", ("p", payment.Id));
        audit.Should().Contain(first.ToString()).And.NotContain("TR-44", "bank references stay in the payment");
    }

    [Theory] // US-05-18-AC2, TS-05-078, VR-05-029
    [InlineData("BankTransfer", null, null, null, 0, "bankReference")]
    [InlineData("Cheque", null, "National Bank", 5, 0, "chequeNumber")]
    [InlineData("Cheque", "1002", "N", 5, 0, "chequeBankName")]
    [InlineData("Cheque", "1002", "National Bank", null, 0, "chequeDueDate")]
    [InlineData("Cheque", "1002", "National Bank", 366, 0, "chequeDueDate")]
    [InlineData("Cheque", "1002", "National Bank", -31, 0, "chequeDueDate")]
    [InlineData("Cheque", "1002", "National Bank", 365, 1, null)]
    [InlineData("Cheque", "1002", "National Bank", -30, 1, null)]
    public async Task A_transfer_and_a_cheque_need_their_details(string method, string? cheque, string? bank, int? dueIn, int recorded, string? field)
    {
        var answer = await Accountant.PostAsync(Payments, new { supplierId = Supplier, paymentDate = Today.Iso(), method, amount = 10, chequeNumber = cheque, chequeBankName = bank, chequeDueDate = dueIn is null ? null : Today.AddDays(dueIn.Value).Iso() }, key: NewKey());

        if (field is not null)
        {
            (answer.Status, answer.Code, answer["errors"].GetProperty(field)[0].GetString()).Should().Be((422, "PROCUREMENT.PAYMENT_METHOD_DETAILS_REQUIRED", "PROCUREMENT.PAYMENT_METHOD_DETAILS_REQUIRED"));
        }

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.supplier_payments WHERE supplier_id = @s", ("s", Supplier))).Should().Be(recorded, answer.Text);
    }

    [Fact] // US-05-18-AC2, TS-05-078, VR-05-028
    public async Task Wrong_amounts_dates_and_methods_are_refused()
    {
        async Task<string?> Refusal(string field, object body)
        {
            var refused = await Accountant.PostAsync(Payments, body, key: NewKey());
            refused.Status.Should().Be(400, refused.Text);
            return refused.FieldError(field);
        }

        foreach (var amount in new[] { 0m, -5m, 1.005m, 100_000_000.01m })
        {
            (await Refusal("amount", Payment(Supplier, amount, Today))).Should().Be("PROCUREMENT.PAYMENT_AMOUNT_INVALID");
        }

        (await Refusal("paymentDate", Payment(Supplier, 5, Today.AddDays(1)))).Should().Be("PROCUREMENT.PAYMENT_DATE_INVALID");
        (await Refusal("method", new { supplierId = Supplier, paymentDate = Today.Iso(), amount = 5, method = "Barter" })).Should().Be("COMMON.INVALID_ENUM");
        (await Refusal("supplierId", new { paymentDate = Today.Iso(), amount = 5, method = "Cash" })).Should().Be("COMMON.REQUIRED");
        (await Accountant.PostAsync(Payments, Payment(Guid.NewGuid(), 5, Today), key: NewKey())).Status.Should().Be(404);
        (await Accountant.PostAsync(Payments, Payment(Supplier, 5, Today))).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
    }

    [Fact] // US-05-18-AC2, TS-05-078, VR-05-030, BR-05-021
    public async Task An_allocation_that_does_not_fit_changes_nothing()
    {
        var invoice = await InvoiceAsync(100);
        var cancelled = await InvoiceAsync(50);
        await pharmacy.CancelSupplierInvoiceAsync(Supplier, cancelled, 50, Today);
        var ofOther = await InvoiceAsync(100, supplier: await pharmacy.SupplierAsync());
        var elsewhere = await InvoiceAsync(100, branch: pharmacy.OtherBranchId);
        async Task<(int, string?)> Refusal(decimal amount, params (Guid, decimal)[] allocations)
        {
            var refused = await Accountant.PostAsync(Payments, Payment(Supplier, amount, Today, allocations), key: NewKey());
            return (refused.Status, refused.Code);
        }

        (await Refusal(500, (invoice, 100.01m))).Should().Be((422, "PROCUREMENT.ALLOCATION_EXCEEDS_OUTSTANDING"));
        (await Refusal(99, (invoice, 100))).Should().Be((422, "PROCUREMENT.ALLOCATION_EXCEEDS_PAYMENT"));
        foreach (var wrong in new[] { cancelled, ofOther, elsewhere, Guid.NewGuid() })
        {
            (await Refusal(50, (wrong, 50))).Should().Be((422, "PROCUREMENT.ALLOCATION_INVOICE_INVALID"));
        }

        (await Refusal(100, (invoice, 40), (invoice, 40))).Should().Be((422, "PROCUREMENT.ALLOCATION_INVOICE_INVALID"), "one invoice is named once");
        (await Refusal(100, (invoice, 0))).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        (await pharmacy.SupplierInvoiceStateAsync(invoice)).Should().Be(("Posted", 0m, 100m));
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.supplier_payments WHERE supplier_id = @s", ("s", Supplier))).Should().Be(0);
        (await BalanceAsync()).Should().Be(100);
    }

    [Fact] // US-05-19-AC1, TS-05-081, FR-05-047, FR-05-048
    public async Task Credit_is_used_later_and_a_reversal_opens_the_invoices_again()
    {
        var (early, late) = (await InvoiceAsync(350), await InvoiceAsync(200));
        var payment = await PaidAsync(600, (early, 350));
        payment["unallocatedAmount"].GetDecimal().Should().Be(250);

        var allocated = Ok(await AllocateAsync(payment.Id, null, (late, 200)));

        allocated["unallocatedAmount"].GetDecimal().Should().Be(50);
        (await pharmacy.SupplierInvoiceStateAsync(late)).Should().Be(("Paid", 200m, 0m));
        (await BalanceAsync()).Should().Be(-50);
        (await pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_PAYMENT_ALLOCATED", payment.Id)).Should().Be(1);

        var reversed = Ok(await ReverseAsync(payment.Id));

        (reversed["status"].GetString(), reversed["allocatedAmount"].GetDecimal(), reversed["unallocatedAmount"].GetDecimal(), reversed["reversalReason"].GetString()).Should().Be(("Reversed", 0m, 0m, "The cheque was refused"));
        reversed["allocations"].EnumerateArray().Select(a => (a.GetProperty("supplierInvoiceId").GetGuid(), a.GetProperty("amount").GetDecimal())).Should().Equal((early, 350), (late, 200), (early, -350), (late, -200));
        foreach (var (invoice, total) in new[] { (early, 350m), (late, 200m) })
        {
            (await pharmacy.SupplierInvoiceStateAsync(invoice)).Should().Be(("Posted", 0m, total));
        }

        (await pharmacy.ScalarAsync<decimal>("SELECT credit FROM procurement.supplier_ledger_entries WHERE source_document_id = @p AND entry_type = 'PaymentReversal'", ("p", payment.Id))).Should().Be(600);
        (await BalanceAsync()).Should().Be(550);
        (await pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_PAYMENT_REVERSED", payment.Id)).Should().Be(1);
    }

    [Fact] // US-05-19-AC2, TS-05-082
    public async Task A_payment_is_reversed_once_and_never_gives_more_than_it_has()
    {
        var invoice = await InvoiceAsync(500);
        var payment = await PaidAsync(100, (invoice, 60));

        var tooMuch = await AllocateAsync(payment.Id, null, (invoice, 40.01m));
        (tooMuch.Status, tooMuch.Code).Should().Be((422, "PROCUREMENT.ALLOCATION_EXCEEDS_PAYMENT"));
        (await AllocateAsync(payment.Id)).FieldError("allocations").Should().Be("COMMON.REQUIRED");
        (await ReverseAsync(payment.Id, reason: "short")).FieldError("reason").Should().Be("PROCUREMENT.REASON_REQUIRED");
        (await pharmacy.SupplierInvoiceStateAsync(invoice)).Should().Be(("PartiallyPaid", 60m, 440m));

        Ok(await ReverseAsync(payment.Id));
        foreach (var again in new[] { await ReverseAsync(payment.Id), await AllocateAsync(payment.Id, null, (invoice, 1)) })
        {
            (again.Status, again.Code).Should().Be((409, "PROCUREMENT.PAYMENT_ALREADY_REVERSED"));
        }

        (await BalanceAsync()).Should().Be(500);
        (await ReverseAsync(Guid.NewGuid())).Status.Should().Be(404);
        (await pharmacy.Owner.PostAsync($"{pharmacy.PaymentsUrl(pharmacy.OtherBranchId)}/{payment.Id}/reverse", new { reason = "Another branch asks" }, key: NewKey())).Status.Should().Be(404, "it belongs to the first branch");
    }

    [Fact] // US-05-18-AC3, US-05-19-AC3, TS-05-079, TS-05-083 (CS-07)
    public async Task Only_those_who_may_see_and_pay_suppliers_do()
    {
        var payment = await PaidAsync(10);
        var keeper = await pharmacy.UserAsync(SystemRoles.Inventory);
        foreach (var refused in new[] { await keeper.GetAsync(Payments), await keeper.GetAsync($"{Payments}/{payment.Id}"), await keeper.PostAsync(Payments, Payment(Supplier, 5, Today), key: NewKey()) })
        {
            (refused.Status, refused.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        }

        (await Accountant.PostAsync($"{Payments}/{payment.Id}/reverse", new { reason = "The cheque was refused" }, key: NewKey())).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "only the owner and managers reverse");
        (await Accountant.GetAsync(pharmacy.PaymentsUrl(pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await pharmacy.Owner.GetAsync($"{pharmacy.PaymentsUrl(pharmacy.OtherBranchId)}/{payment.Id}")).Status.Should().Be(404);
    }

    [Fact] // CS-11, NFR-05-005, SAC-05-04
    public async Task Ten_equal_requests_pay_once()
    {
        var invoice = await InvoiceAsync(1000);
        var (key, body) = (NewKey(), Payment(Supplier, 100, Today, (invoice, 100)));

        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Accountant.PostAsync(Payments, body, key: key)));

        answers.Should().OnlyContain(a => a.Status == 201 || a.Status == 503);
        answers.Where(a => a.Status == 201).Select(a => a.Id).Distinct().Should().ContainSingle();
        (await pharmacy.SupplierInvoiceStateAsync(invoice)).Should().Be(("PartiallyPaid", 100m, 900m));
        (await BalanceAsync()).Should().Be(900);
        (await Accountant.PostAsync(Payments, Payment(Supplier, 101, Today), key: key)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");

        var id = answers.First(a => a.Status == 201).Id;
        var (reverseKey, reversals) = (NewKey(), new List<ApiResponse>());
        for (var i = 0; i < 2; i++) reversals.Add(await ReverseAsync(id, reverseKey));
        reversals.Should().OnlyContain(r => r.Status == 200);
        (await BalanceAsync()).Should().Be(1000);
    }

    [Fact] // FR-05-046: the row locks of the invoices
    public async Task Payments_at_the_same_time_never_pay_an_invoice_twice()
    {
        var (a, b) = (await InvoiceAsync(300), await InvoiceAsync(300));
        // Every second one names the invoices in the other order, which would be a deadlock without a fixed lock order.
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Accountant.PostAsync(Payments, i % 2 == 0 ? Payment(Supplier, 200, Today, (a, 100), (b, 100)) : Payment(Supplier, 200, Today, (b, 100), (a, 100)), key: NewKey())));

        answers.Count(r => r.Status == 201).Should().Be(3, string.Join("\n", answers.Select(r => r.Text)));
        answers.Where(r => r.Status != 201).Should().OnlyContain(r => r.Status == 422);
        foreach (var invoice in new[] { a, b })
        {
            (await pharmacy.SupplierInvoiceStateAsync(invoice)).Should().Be(("Paid", 300m, 0m));
        }

        (await BalanceAsync()).Should().Be(0);
    }

    [Fact] // FR-05-047, FR-05-048: the row lock of the payment
    public async Task Allocations_and_a_reversal_at_the_same_time_leave_one_result()
    {
        var invoices = new List<Guid>();
        for (var i = 0; i < 6; i++) invoices.Add(await InvoiceAsync(100));
        var payment = await PaidAsync(300);

        var allocations = await Task.WhenAll(invoices.Select(i => AllocateAsync(payment.Id, null, (i, 100))));
        allocations.Count(r => r.Status == 200).Should().Be(3);
        allocations.Where(r => r.Status != 200).Should().OnlyContain(r => r.Code == "PROCUREMENT.ALLOCATION_EXCEEDS_PAYMENT");

        var reversals = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ReverseAsync(payment.Id)));
        reversals.Count(r => r.Status == 200).Should().Be(1);
        reversals.Where(r => r.Status != 200).Should().OnlyContain(r => r.Code == "PROCUREMENT.PAYMENT_ALREADY_REVERSED");
        (await BalanceAsync()).Should().Be(600);
    }

    [Fact] // CS-10, BR-G-19: a failure at any table that a payment writes
    public async Task A_failure_in_the_middle_leaves_no_trace()
    {
        var invoice = await InvoiceAsync(500);
        var payment = await PaidAsync(300, (invoice, 100));
        string[] allocating = ["procurement.supplier_payment_allocations", "procurement.supplier_invoices", "procurement.supplier_payments", "platform.audit_logs"];
        static async Task MustSucceed(Task<ApiResponse> request)
        {
            if ((await request).Status is not (200 or 201)) throw new InvalidOperationException("refused");
        }

        await pharmacy.AssertNoTraceAsync([.. allocating, "procurement.supplier_ledger_entries", "org.document_sequences"], () => MustSucceed(Accountant.PostAsync(Payments, Payment(Supplier, 50, Today, (invoice, 50)), key: NewKey())));
        await pharmacy.AssertNoTraceAsync(allocating, () => MustSucceed(AllocateAsync(payment.Id, null, (invoice, 50))));
        await pharmacy.AssertNoTraceAsync([.. allocating, "procurement.supplier_ledger_entries"], () => MustSucceed(ReverseAsync(payment.Id)));
        (await BalanceAsync()).Should().Be(200);
    }

    [Fact] // BR-05-022
    public async Task Recorded_payments_and_allocations_cannot_be_changed_in_the_database()
    {
        var payment = await PaidAsync(50, (await InvoiceAsync(50), 50));
        foreach (var sql in new[]
        {
            "UPDATE procurement.supplier_payment_allocations SET amount = 1 WHERE supplier_payment_id = @p", "DELETE FROM procurement.supplier_payment_allocations WHERE supplier_payment_id = @p",
            "UPDATE procurement.supplier_payments SET amount = 60 WHERE id = @p", "UPDATE procurement.supplier_payments SET notes = 'x' WHERE id = @p", "DELETE FROM procurement.supplier_payments WHERE id = @p",
        })
        {
            await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("p", payment.Id))).Should().ThrowAsync<PostgresException>(sql);
        }
    }

    [Fact] // SPEC-05 §17: not even when everything is logged and the payment fails
    public async Task Bank_references_and_cheque_numbers_are_not_logged()
    {
        await using var host = pharmacy.Factory.WithWebHostBuilder(b => b.UseSetting("Serilog:MinimumLevel", "Verbose"));
        using var client = host.CreateClient();
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u LIMIT 1", ("u", Accountant.Id));
        var token = host.Services.GetRequiredService<TokenService>().CreateAccessToken(Accountant.Id, pharmacy.OrganizationId, session);
        async Task<int> PayAsync(object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Payments) { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new("Bearer", token);
            request.Headers.Add("Idempotency-Key", NewKey());
            return (int)(await client.SendAsync(request)).StatusCode;
        }

        var transfer = new { supplierId = Supplier, paymentDate = Today.Iso(), method = "BankTransfer", amount = 10, bankReference = "REF-778899" };
        var cheque = new { supplierId = Supplier, paymentDate = Today.Iso(), method = "Cheque", amount = 10, chequeNumber = "CHQ-665544", chequeBankName = "National Bank", chequeDueDate = Today.Iso() };
        var (console, log) = (Console.Out, new StringWriter());
        Console.SetOut(TextWriter.Synchronized(log));
        try
        {
            (await PayAsync(transfer), await PayAsync(cheque)).Should().Be((201, 201));
            await pharmacy.DuringAsync("procurement.supplier_payments", Faults.Error, async () => (await PayAsync(transfer), await PayAsync(cheque)).Should().Be((500, 500)));
        }
        finally
        {
            Console.SetOut(console);
        }

        log.ToString().Should().Contain("injected fault").And.NotContain("REF-778899").And.NotContain("CHQ-665544");
    }

    [Fact] // FR-05-006
    public async Task An_inactive_supplier_is_still_paid()
    {
        var invoice = await InvoiceAsync(100);
        Ok(await pharmacy.Owner.PostAsync($"/api/v1/suppliers/{Supplier}/deactivate", new { reason = "No longer delivers" }));
        await PaidAsync(100, (invoice, 100));
        (await pharmacy.SupplierInvoiceStateAsync(invoice)).Status.Should().Be("Paid");
    }

    [Fact] // SPEC-05 §10.1
    public async Task The_list_filters_and_shows_no_bank_details()
    {
        var invoice = await InvoiceAsync(100);
        var full = await PaidAsync(100, (invoice, 100));
        var credit = Ok(await Accountant.PostAsync(Payments, new { supplierId = Supplier, paymentDate = Today.AddDays(-2).Iso(), method = "BankTransfer", amount = 70, bankReference = "SECRET-REF" }, key: NewKey()), 201);
        var reversed = await PaidAsync(30);
        Ok(await ReverseAsync(reversed.Id));
        async Task<Guid[]> ListAsync(string filter)
        {
            var list = Ok(await Accountant.GetAsync($"{Payments}?supplierId={Supplier}&{filter}"));
            list.Text.Should().NotContain("SECRET-REF");
            return [.. list["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
        }

        (await ListAsync("")).Should().Equal(reversed.Id, full.Id, credit.Id);
        (await ListAsync("withCredit=true")).Should().Equal(credit.Id);
        (await ListAsync("status=Reversed")).Should().Equal(reversed.Id);
        (await ListAsync("method=Cash&status=Recorded")).Should().Equal(full.Id);
        (await ListAsync($"to={Today.AddDays(-1).Iso()}")).Should().Equal(credit.Id);
        (await ListAsync($"number={full["number"].GetString()![^6..]}")).Should().Equal(full.Id);
        (await Accountant.GetAsync($"{Payments}?status=Lost")).FieldError("status").Should().Be("COMMON.INVALID_ENUM");
    }
}
