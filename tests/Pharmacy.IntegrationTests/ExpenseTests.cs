using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.CashDrawer;
using static Pharmacy.IntegrationTests.ReportData;

namespace Pharmacy.IntegrationTests;

/// <summary>Expense categories, expenses and their report (US-09-14), and expenses paid from the drawer with their reversal (US-09-15).</summary>
public sealed class ExpenseTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Categories = "/api/v1/expense-categories";
    private static readonly byte[] Pdf = [.. "%PDF-1.7 receipt"u8];

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private string Expenses(Guid? branch = null) => $"/api/v1/branches/{branch ?? pharmacy.BranchId}/expenses";

    private async Task<Guid> CategoryAsync(string? name = null)
    {
        name ??= CatalogData.Unique("Category");
        var created = await pharmacy.Owner.PostAsync(Categories, new { nameAr = $"بند {name}", nameEn = name });
        created.Status.Should().Be(201, created.Text);
        return created.Id;
    }

    private static object Expense(Guid category, decimal amount = 125, string date = "2026-11-09", string method = "Cash", string source = "External", string? description = "Electricity", string? reference = null)
        => new { expenseCategoryId = category, amount, expenseDate = date, paymentMethod = method, paymentSource = source, description, referenceNumber = reference };

    private Task<ApiResponse> RecordAsync(TestUser user, object expense, Guid? branch = null, string? key = null) => user.PostAsync(Expenses(branch), expense, key: key ?? NewKey());

    private Task<ApiResponse> ReverseAsync(TestUser user, Guid id, string? reason = "Entered twice", string? key = null) => user.PostAsync($"{Expenses()}/{id}/reverse", new { reason }, key: key ?? NewKey());

    private static ApiResponse Created(ApiResponse answer)
    {
        answer.Status.Should().Be(201, answer.Text);
        return answer;
    }

    private static decimal Amount(ApiResponse report) => report["totals"].GetProperty("amount").GetDecimal();

    [Fact] // US-09-14-AC1 (10 x 12.50 = 125.00), TS-09-079, FR-09-034, FR-09-035
    public async Task An_expense_counts_in_its_branch_and_category_on_its_date()
    {
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        pharmacy.SetClock("2026-11-09T10:00:00");
        var (electricity, rent) = (await CategoryAsync("Electricity"), await CategoryAsync("Rent"));

        var recorded = Created(await RecordAsync(accountant, Expense(electricity, 10 * 12.50m, reference: " E-77 ")));
        Created(await RecordAsync(pharmacy.Owner, Expense(rent, 4000, "2026-11-01", "BankTransfer")));
        Created(await RecordAsync(pharmacy.Owner, Expense(electricity, 99), pharmacy.OtherBranchId));
        Created(await RecordAsync(pharmacy.Owner, Expense(electricity, 50, "2026-10-31")));

        (recorded["status"].GetString(), recorded["amount"].GetDecimal(), recorded["referenceNumber"].GetString(), recorded["recordedByName"].GetString()).Should().Be(("Approved", 125m, "E-77", "Test ACCOUNTANT"));
        recorded["cashSessionId"].ValueKind.Should().Be(JsonValueKind.Null);
        (await pharmacy.AuditCountAsync("FINANCE.EXPENSE_RECORDED", recorded.Id)).Should().Be(1);
        (await accountant.GetAsync($"{Expenses()}/{recorded.Id}")).Text.Should().Be(recorded.Text);
        (await accountant.GetAsync(Expenses() + "?from=2026-11-01")).Items().Select(e => e.GetProperty("amount").GetDecimal()).Should().Equal(125, 4000);

        const string november = "expenses?from=2026-11-01&to=2026-11-09";
        var report = await accountant.ReportAsync(november);
        report.Items().Select(r => r.GetProperty("amount").GetDecimal()).Should().Equal(4000, 125);
        Amount(report).Should().Be(4125);
        report["totals"].GetProperty("categories").EnumerateArray().Select(c => (c.GetProperty("category").GetProperty("nameEn").GetString(), c.GetProperty("amount").GetDecimal())).Should().Equal(("Rent", 4000m), ("Electricity", 125m));
        var byCategory = await accountant.ReportAsync(november + "&groupBy=category&sort=amount");
        byCategory.Items().Select(r => r.GetProperty("amount").GetDecimal()).Should().Equal(125, 4000);
        Amount(byCategory).Should().Be(4125);
        Amount(await accountant.ReportAsync(november + $"&categoryId={electricity}")).Should().Be(125);
        Amount(await accountant.ReportAsync(november + "&paymentMethod=BankTransfer")).Should().Be(4000);
        (await accountant.CsvAsync(november + "&format=csv")).Select(l => $"{l[0]} {l[^1]}").Should().Equal("Date Amount", "2026-11-01 4000.00", "2026-11-09 125.00", "Rent 4000.00", "Electricity 125.00", "Total 4125.00");
    }

    [Fact] // US-09-14-AC2, TS-09-080, VR-09-015 to VR-09-019
    public async Task Wrong_expenses_are_refused_and_change_nothing()
    {
        pharmacy.SetClock("2026-11-09T10:00:00");
        var (category, old) = (await CategoryAsync(), await CategoryAsync());
        (await pharmacy.Owner.PostAsync($"{Categories}/{old}/deactivate")).Status.Should().Be(200);
        var before = await pharmacy.ScalarAsync<long>("SELECT (SELECT count(*) FROM finance.expenses) + (SELECT count(*) FROM sales.cash_movements)");
        foreach (var (expense, field, code) in new[]
        {
            (Expense(category, 0), "amount", "FINANCE.EXPENSE_AMOUNT_INVALID"), (Expense(category, 1.001m), "amount", "FINANCE.EXPENSE_AMOUNT_INVALID"), (Expense(category, 10_000_000), "amount", "FINANCE.EXPENSE_AMOUNT_INVALID"),
            (Expense(old), "expenseCategoryId", "FINANCE.EXPENSE_CATEGORY_INACTIVE"), (Expense(Guid.NewGuid()), "expenseCategoryId", "FINANCE.EXPENSE_CATEGORY_INACTIVE"),
            (Expense(category, date: "2026-11-10"), "expenseDate", "FINANCE.EXPENSE_DATE_OUT_OF_RANGE"), (Expense(category, date: "2026-10-08"), "expenseDate", "FINANCE.EXPENSE_DATE_OUT_OF_RANGE"),
            (Expense(category, method: "Cheque"), "paymentMethod", "FINANCE.EXPENSE_PAYMENT_INVALID"), (Expense(category, method: "Card", source: "CashDrawer"), "paymentMethod", "FINANCE.EXPENSE_PAYMENT_INVALID"),
            (Expense(category, source: "Safe"), "paymentSource", "FINANCE.EXPENSE_PAYMENT_INVALID"), (Expense(category, description: "  "), "description", "FINANCE.EXPENSE_FIELD_INVALID"),
            (Expense(category, reference: new string('9', 51)), "referenceNumber", "FINANCE.EXPENSE_FIELD_INVALID"),
        })
        {
            (await RecordAsync(pharmacy.Owner, expense)).FieldError(field).Should().Be(code);
        }

        (await pharmacy.Owner.PostAsync(Expenses(), Expense(category))).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await pharmacy.ScalarAsync<long>("SELECT (SELECT count(*) FROM finance.expenses) + (SELECT count(*) FROM sales.cash_movements)")).Should().Be(before);
        Created(await RecordAsync(pharmacy.Owner, Expense(category, date: "2026-10-09"))); // 31 days
        await pharmacy.SetAsync("/api/v1/settings/organization", "ExpenseBackdateDays", 0);
        (await RecordAsync(pharmacy.Owner, Expense(category, date: "2026-11-08"))).FieldError("expenseDate").Should().Be("FINANCE.EXPENSE_DATE_OUT_OF_RANGE");
        await pharmacy.SetAsync("/api/v1/settings/organization", "ExpenseBackdateDays", 31);
    }

    [Fact] // US-09-14-AC3, US-09-15-AC3, TS-09-081, TS-09-085
    public async Task Expenses_need_their_permission_and_the_branch()
    {
        var category = await CategoryAsync();
        var (cashier, pharmacist, manager) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Pharmacist), await pharmacy.UserAsync(SystemRoles.Manager));
        foreach (var user in new[] { cashier, pharmacist })
        {
            (await RecordAsync(user, Expense(category))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            (await user.GetAsync(Expenses())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            (await user.GetAsync(Categories)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            (await user.GetAsync(pharmacy.ReportUrl("expenses?preset=Today"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        }

        (await RecordAsync(manager, Expense(category), pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.GetAsync(pharmacy.ReportUrl("expenses?preset=Today", pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.GetAsync($"{Expenses()}/{Guid.NewGuid()}")).Code.Should().Be("FINANCE.EXPENSE_NOT_FOUND");
        pharmacy.SetClock("2026-11-09T10:00:00");
        var elsewhere = Created(await RecordAsync(pharmacy.Owner, Expense(category), pharmacy.OtherBranchId));
        (await ReverseAsync(pharmacy.Owner, elsewhere.Id)).Code.Should().Be("FINANCE.EXPENSE_NOT_FOUND", "it is an expense of the other branch");
    }

    [Fact] // FR-09-033, VR-09-013, VR-09-014
    public async Task Categories_have_unique_names_and_are_deactivated_not_deleted()
    {
        var name = CatalogData.Unique("Rent");
        var created = await pharmacy.Owner.PostAsync(Categories, new { nameAr = $"إيجار {name}", nameEn = name });
        var url = $"{Categories}/{created.Id}";
        (await pharmacy.Owner.PostAsync(Categories, new { nameAr = CatalogData.Unique("أخرى"), nameEn = name.ToUpperInvariant() })).Code.Should().Be("FINANCE.EXPENSE_CATEGORY_NAME_DUPLICATE");
        (await pharmacy.Owner.PostAsync(Categories, new { nameAr = " ", nameEn = new string('x', 101) })).FieldError("nameAr").Should().Be("FINANCE.EXPENSE_CATEGORY_NAME_INVALID");
        var renamed = new { nameAr = $"إيجارات {name}", nameEn = name + "s" };
        (await pharmacy.Owner.PutAsync(url, renamed)).Status.Should().Be(428);
        (await pharmacy.Owner.PutAsync(url, renamed, "\"1\"")).Status.Should().Be(412);
        (await pharmacy.Owner.PutAsync(url, renamed, created.ETag)).Status.Should().Be(200);
        (await pharmacy.Owner.PostAsync($"{url}/deactivate"))["isActive"].GetBoolean().Should().BeFalse();
        (await pharmacy.Owner.PostAsync($"{url}/deactivate")).Status.Should().Be(200);
        (await pharmacy.Owner.GetAsync(Categories + "?isActive=true")).Items().Should().NotContain(c => c.GetProperty("id").GetGuid() == created.Id);
        (await pharmacy.Owner.PostAsync($"{url}/activate"))["isActive"].GetBoolean().Should().BeTrue();
        (await pharmacy.AuditCountAsync("FINANCE.EXPENSE_CATEGORY_CHANGED", created.Id)).Should().Be(4);
        (await pharmacy.Owner.PostAsync($"{Categories}/{Guid.NewGuid()}/activate")).Code.Should().Be("FINANCE.EXPENSE_CATEGORY_NOT_FOUND");

        var same = CatalogData.Unique("Same");
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync(Categories, new { nameAr = same, nameEn = same })));
        answers.Select(a => a.Status).Order().Should().Equal(201, 409, 409, 409, 409);
    }

    [Fact] // FR-09-034, VR-09-020, VR-09-021
    public async Task An_expense_has_up_to_five_photos_or_documents()
    {
        var expense = Created(await RecordAsync(pharmacy.Owner, Expense(await CategoryAsync(), date: PrescriptionData.Today.Iso()))).Id;
        var url = $"{Expenses()}/{expense}/attachments";
        (await pharmacy.Owner.UploadAsync(url, "MZ program"u8.ToArray())).Code.Should().Be("FINANCE.ATTACHMENT_INVALID");
        var first = Created(await pharmacy.Owner.UploadAsync(url, Pdf));
        first["attachments"][0].GetProperty("contentType").GetString().Should().Be("application/pdf");
        (await pharmacy.Owner.GetAsync($"{url}/{first["attachments"][0].GetProperty("id").GetGuid()}")).Text.Should().Be("%PDF-1.7 receipt");
        (await pharmacy.Owner.GetAsync($"{url}/{Guid.NewGuid()}")).Status.Should().Be(404);

        var more = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => pharmacy.Owner.UploadAsync(url, Pdf)));

        more.Count(a => a.Status == 201).Should().Be(4);
        more.Where(a => a.Status != 201).Should().OnlyContain(a => a.Code == "FINANCE.ATTACHMENT_LIMIT_EXCEEDED");
        (await pharmacy.AuditCountAsync("FINANCE.EXPENSE_CHANGED", expense)).Should().Be(5);
    }

    [Fact] // FR-09-034, BRQ-14: the backup knows the file by its hash, and a lost file is said, not a crash
    public async Task An_attachment_has_a_hash_and_a_lost_file_is_reported()
    {
        var expense = Created(await RecordAsync(pharmacy.Owner, Expense(await CategoryAsync(), date: PrescriptionData.Today.Iso()))).Id;
        var url = $"{Expenses()}/{expense}/attachments";
        var attachment = Created(await pharmacy.Owner.UploadAsync(url, Pdf))["attachments"][0].GetProperty("id").GetGuid();

        (await pharmacy.ScalarAsync<string>("SELECT sha256 FROM finance.expense_attachments WHERE id = @id", ("id", attachment))).Should().Be(Convert.ToHexStringLower(SHA256.HashData(Pdf)));
        var file = (await pharmacy.ScalarAsync<Guid>("SELECT file_id FROM finance.expense_attachments WHERE id = @id", ("id", attachment))).ToString("N");
        File.Delete(Path.Combine(pharmacy.Factory.FilesPath, file[..2], file));

        var lost = await pharmacy.Owner.GetAsync($"{url}/{attachment}");
        (lost.Status, lost.Code).Should().Be((503, "FINANCE.ATTACHMENT_UNAVAILABLE"));
    }

    [Fact] // OD-G-01: a file that could not be checked is not stored
    public async Task An_infected_or_unchecked_file_is_refused()
    {
        var expense = Created(await RecordAsync(pharmacy.Owner, Expense(await CategoryAsync(), date: PrescriptionData.Today.Iso()))).Id;
        var url = $"{Expenses()}/{expense}/attachments";
        var options = pharmacy.Factory.Services.GetRequiredService<ClamAvOptions>();
        try
        {
            using (var clamd = new FakeClamd())
            {
                (options.Host, options.Port, options.TimeoutSeconds) = ("127.0.0.1", clamd.Port, 5);
                (await pharmacy.Owner.UploadAsync(url, [.. Pdf, .. " HARMFUL"u8])).Code.Should().Be("FINANCE.ATTACHMENT_INVALID");
                (await pharmacy.Owner.UploadAsync(url, [.. Pdf, .. " STRANGE"u8])).Code.Should().Be("FINANCE.ATTACHMENT_NOT_CHECKED");
                Created(await pharmacy.Owner.UploadAsync(url, Pdf));
            }

            var unchecked_ = await pharmacy.Owner.UploadAsync(url, Pdf);
            (unchecked_.Status, unchecked_.Code).Should().Be((503, "FINANCE.ATTACHMENT_NOT_CHECKED"));
        }
        finally
        {
            options.Host = null;
        }

        (await pharmacy.Owner.GetAsync($"{Expenses()}/{expense}"))["attachments"].GetArrayLength().Should().Be(1);
    }

    [Fact] // US-09-15-AC1, TS-09-083, FR-09-036, FR-09-037, BR-09-010, BR-09-012, SAC-09-09, US-09-07-AC1 (expense payouts)
    public async Task A_payout_leaves_the_drawer_and_its_reversal_goes_into_an_open_one()
    {
        var category = await CategoryAsync();
        var (manager, other) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Manager));
        pharmacy.SetClock("2026-08-01T10:00:00");
        var drawer = await OpenAsync(manager, 500);
        await drawer.SellAsync(300);

        var expense = Created(await RecordAsync(manager, Expense(category, 125, "2026-08-01", source: "CashDrawer")));

        expense["cashSessionId"].GetGuid().Should().Be(drawer.Id);
        (await drawer.LedgerSumAsync()).Should().Be(675);
        (await pharmacy.ScalarAsync<string>("SELECT type || ' ' || amount || ' ' || source_document_type || ' ' || business_date FROM sales.cash_movements WHERE source_document_id = @e", ("e", expense.Id))).Should().Be("ExpensePayout -125.00 Expense 2026-08-01");
        (await other.GetAsync($"{drawer.Url}/report")).Body.Numbers("cashSales", "cashOut", "expensePayouts", "expensePayoutReversals", "expectedCash").Should().Equal(300, 0, 125, 0, 675);
        (await drawer.CloseAsync(675)).Status.Should().Be(200);
        var z = await other.GetAsync($"{drawer.Url}/report");
        z["session"].GetProperty("closing").Numbers("expectedCash", "variance").Should().Equal(675, 0);

        // The session that paid is closed and stays as it is; the money goes into the drawer of the one who takes it back.
        pharmacy.SetClock("2026-08-03T10:00:00");
        (await ReverseAsync(other, expense.Id)).Code.Should().Be("FINANCE.CASH_SESSION_NOT_OPEN");
        var second = await OpenAsync(other, 100);
        var reversed = await ReverseAsync(other, expense.Id);

        reversed.Status.Should().Be(200, reversed.Text);
        reversed["status"].GetString().Should().Be("Reversed");
        reversed["reversal"].GetProperty("cashSessionId").GetGuid().Should().Be(second.Id);
        (await second.LedgerSumAsync()).Should().Be(225);
        (await other.GetAsync($"{drawer.Url}/report")).Text.Should().Be(z.Text, "a Z-report never changes");
        (await manager.GetAsync($"{second.Url}/report")).Body.Numbers("openingFloat", "expensePayouts", "expensePayoutReversals", "expectedCash").Should().Equal(100, 0, 125, 225);
        Amount(await manager.ReportAsync("expenses?from=2026-08-01&to=2026-08-01")).Should().Be(125, "the past stays as it was");
        Amount(await manager.ReportAsync("expenses?from=2026-08-03&to=2026-08-03")).Should().Be(-125);
        var both = await manager.ReportAsync("expenses?from=2026-08-01&to=2026-08-03");
        both.Items().Select(r => (r.GetProperty("entry").GetProperty("kind").GetString(), r.GetProperty("amount").GetDecimal())).Should().Equal(("Expense", 125m), ("Reversal", -125m));
        Amount(both).Should().Be(0);
        (await pharmacy.AuditCountAsync("FINANCE.EXPENSE_CHANGED", expense.Id)).Should().Be(1);
    }

    [Fact] // US-09-15-AC2, TS-09-084, VR-09-022 to VR-09-024, CS-11
    public async Task A_payout_or_reversal_that_is_not_possible_changes_nothing()
    {
        var (category, manager) = (await CategoryAsync(), await pharmacy.UserAsync(SystemRoles.Manager));
        var today = PrescriptionData.Today.Iso();
        (await RecordAsync(manager, Expense(category, 10, today, source: "CashDrawer"))).Code.Should().Be("FINANCE.CASH_SESSION_NOT_OPEN");
        var drawer = await OpenAsync(manager, 100);
        (await RecordAsync(manager, Expense(category, 100.01m, today, source: "CashDrawer"))).Code.Should().Be("FINANCE.INSUFFICIENT_DRAWER_CASH");
        (await drawer.LedgerSumAsync()).Should().Be(100);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM finance.expenses WHERE expense_category_id = @c", ("c", category))).Should().Be(0);

        var key = NewKey();
        var body = Expense(category, 40, today, source: "CashDrawer");
        var first = Created(await RecordAsync(manager, body, key: key));
        (await RecordAsync(manager, body, key: key)).Text.Should().Be(first.Text);
        (await RecordAsync(manager, Expense(category, 41, today), key: key)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
        (await drawer.LedgerSumAsync()).Should().Be(60);

        (await ReverseAsync(manager, first.Id, "no")).FieldError("reason").Should().Be("FINANCE.EXPENSE_FIELD_INVALID");
        var reversals = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ReverseAsync(manager, first.Id)));
        reversals.Count(r => r.Status == 200).Should().Be(1);
        reversals.Where(r => r.Status != 200).Should().OnlyContain(r => r.Status == 422 && r.Code == "FINANCE.EXPENSE_NOT_REVERSIBLE");
        (await drawer.LedgerSumAsync()).Should().Be(100);

        var payouts = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RecordAsync(manager, Expense(category, 60, today, source: "CashDrawer"))));
        payouts.Count(r => r.Status == 201).Should().Be(1, "there is cash for one of them");
        (await drawer.LedgerSumAsync()).Should().Be(40);
    }

    [Fact] // FR-09-036: the payout is in the expected cash of the closing, or it is refused
    public async Task A_payout_during_the_closing_is_counted_or_refused()
    {
        var (category, manager) = (await CategoryAsync(), await pharmacy.UserAsync(SystemRoles.Manager));
        for (var i = 0; i < 5; i++)
        {
            var drawer = await OpenAsync(manager, 100);
            var payout = RecordAsync(manager, Expense(category, 30, PrescriptionData.Today.Iso(), source: "CashDrawer"));
            var close = drawer.CloseAsync(100, "The electrician was paid");
            await Task.WhenAll(payout, close);

            (await close).Status.Should().Be(200);
            var paid = (await payout).Status == 201;
            if (!paid) (await payout).Code.Should().Be("FINANCE.CASH_SESSION_NOT_OPEN");
            (await close)["closing"].GetProperty("expectedCash").GetDecimal().Should().Be(paid ? 70 : 100).And.Be(await drawer.LedgerSumAsync());
        }
    }

    [Fact] // BR-09-011: also for whoever writes to the database directly
    public async Task An_expense_is_never_edited()
    {
        var expense = Created(await RecordAsync(pharmacy.Owner, Expense(await CategoryAsync(), date: PrescriptionData.Today.Iso()))).Id;
        foreach (var sql in new[] { "UPDATE finance.expenses SET amount = 1 WHERE id = @e", "DELETE FROM finance.expenses WHERE id = @e", "UPDATE finance.expenses SET status = 'Reversed' WHERE id = @e" })
        {
            await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("e", expense))).Should().ThrowAsync<PostgresException>();
        }

        (await ReverseAsync(pharmacy.Owner, expense)).Status.Should().Be(200, "money from elsewhere needs no drawer (SPEC-09 §13 case 16)");
        await FluentActions.Awaiting(() => pharmacy.ExecuteAsync("UPDATE finance.expenses SET status = 'Approved' WHERE id = @e", ("e", expense))).Should().ThrowAsync<PostgresException>();
    }
}
