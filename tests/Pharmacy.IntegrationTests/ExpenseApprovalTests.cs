using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.CashDrawer;
using static Pharmacy.IntegrationTests.ReportData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-09-16: from the limit of the settings an expense waits for another person.</summary>
public sealed class ExpenseApprovalTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Settings = "/api/v1/settings/organization";
    private const string Threshold = "ExpenseApprovalThreshold";

    private Guid _category;
    private TestUser _manager = null!;
    private TestUser _accountant = null!;

    private string Expenses => $"/api/v1/branches/{pharmacy.BranchId}/expenses";

    public async Task InitializeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        await pharmacy.SetAsync(Settings, Threshold, "125.00");
        var name = CatalogData.Unique("Category");
        _category = (await pharmacy.Owner.PostAsync("/api/v1/expense-categories", new { nameAr = name, nameEn = name })).Id;
        (_manager, _accountant) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Accountant));
    }

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private async Task<ApiResponse> RecordAsync(TestUser user, decimal amount, string source = "External", string? date = null)
    {
        var recorded = await user.PostAsync(Expenses, new { expenseCategoryId = _category, amount, expenseDate = date ?? PrescriptionData.Today.Iso(), paymentMethod = "Cash", paymentSource = source, description = "Air conditioner" }, key: NewKey());
        recorded.Status.Should().Be(201, recorded.Text);
        return recorded;
    }

    private Task<ApiResponse> ApproveAsync(TestUser user, Guid id, string? key = null) => user.PostAsync($"{Expenses}/{id}/approve", key: key ?? NewKey());

    private Task<ApiResponse> RejectAsync(TestUser user, Guid id, string? reason = "Too expensive") => user.PostAsync($"{Expenses}/{id}/reject", new { reason }, key: NewKey());

    private static string? Status(ApiResponse expense) => expense["status"].GetString();

    private async Task<decimal> ReportedAsync(string date) => (await pharmacy.Owner.ReportAsync($"expenses?from={date}&to={date}"))["totals"].GetProperty("amount").GetDecimal();

    private async Task<decimal> SummaryAsync(string date)
        => (await pharmacy.Owner.ReportAsync($"operating-summary?from={date}&to={date}")).Items().Single(l => l.GetProperty("line").GetString() == "expenses").GetProperty("amount").GetDecimal();

    private Task<long> ToldAsync(string type, Guid expense, TestUser user)
        => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id WHERE n.type = @t AND n.entity_id = @e AND r.user_id = @u", ("t", type), ("e", expense), ("u", user.Id));

    [Fact] // US-09-16-AC1 (10 x 12.50 = 125.00), TS-09-087, FR-09-038, BR-09-012, BR-09-013
    public async Task An_expense_at_the_limit_counts_only_after_somebody_else_approved_it()
    {
        pharmacy.SetClock("2026-10-05T10:00:00");
        const string day = "2026-10-04";
        Status(await RecordAsync(_manager, 124.99m, date: day)).Should().Be("Approved", "it is below the limit");
        var waiting = await RecordAsync(_manager, 10 * 12.50m, date: day);

        Status(waiting).Should().Be("PendingApproval");
        waiting["recordedByUserId"].GetGuid().Should().Be(_manager.Id);
        (await ReportedAsync(day)).Should().Be(124.99m);
        (await SummaryAsync(day)).Should().Be(124.99m);
        (await _manager.GetAsync(Expenses + "?status=PendingApproval")).Items().Select(e => e.GetProperty("id").GetGuid()).Should().Contain(waiting.Id);
        (await ToldAsync("EXPENSE_PENDING_APPROVAL", waiting.Id, _accountant)).Should().Be(1);
        (await ToldAsync("EXPENSE_PENDING_APPROVAL", waiting.Id, _manager)).Should().Be(0, "nobody decides about their own expense");
        (await ApproveAsync(_manager, waiting.Id)).Code.Should().Be("FINANCE.EXPENSE_SELF_APPROVAL_FORBIDDEN");
        (await RejectAsync(_manager, waiting.Id)).Code.Should().Be("FINANCE.EXPENSE_SELF_APPROVAL_FORBIDDEN");
        await StoreAsync();

        pharmacy.SetClock("2026-10-06T10:00:00");
        var approved = await ApproveAsync(_accountant, waiting.Id);

        (approved.Status, Status(approved)).Should().Be((200, "Approved"), approved.Text);
        approved["decision"].GetProperty("byName").GetString().Should().Be("Test ACCOUNTANT");
        (await ReportedAsync(day)).Should().Be(249.99m, "it counts on its own day");
        (await SummaryAsync(day)).Should().Be(249.99m, "also before the stored figures are made again");
        await StoreAsync();
        (await pharmacy.ScalarAsync<decimal>("SELECT expenses FROM finance.daily_branch_summaries WHERE branch_id = @b AND business_date = '2026-10-04'", ("b", pharmacy.BranchId))).Should().Be(249.99m);
        (await ToldAsync("EXPENSE_APPROVED", waiting.Id, _manager)).Should().Be(1);
        (await ToldAsync("EXPENSE_APPROVED", waiting.Id, _accountant)).Should().Be(0);
        (await pharmacy.AuditCountAsync("FINANCE.EXPENSE_CHANGED", waiting.Id)).Should().Be(1);

        var reversed = await _manager.PostAsync($"{Expenses}/{waiting.Id}/reverse", new { reason = "Goods returned" }, key: NewKey());
        Status(reversed).Should().Be("Reversed");
        (await ReportedAsync("2026-10-06")).Should().Be(-125);

        Task StoreAsync() => pharmacy.Factory.Services.GetServices<IBackgroundJob>().OfType<DailySummaryJob>().Single().RunAsync(CancellationToken.None);
    }

    [Fact] // US-09-16-AC2, TS-09-088, VR-09-024, VR-09-025, VR-09-027
    public async Task A_rejected_expense_counts_nowhere_and_is_final()
    {
        pharmacy.SetClock("2026-09-10T10:00:00");
        var waiting = await RecordAsync(_manager, 500, date: "2026-09-10");
        (await _manager.PostAsync($"{Expenses}/{waiting.Id}/reverse", new { reason = "Entered twice" }, key: NewKey())).Code.Should().Be("FINANCE.EXPENSE_NOT_REVERSIBLE");
        (await RejectAsync(_accountant, waiting.Id, " no ")).FieldError("reason").Should().Be("FINANCE.EXPENSE_FIELD_INVALID");
        (await _accountant.PostAsync($"{Expenses}/{waiting.Id}/approve")).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");

        var rejected = await RejectAsync(_accountant, waiting.Id);

        (rejected.Status, Status(rejected), rejected["decision"].GetProperty("reason").GetString()).Should().Be((200, "Rejected", "Too expensive"));
        (await ApproveAsync(pharmacy.Owner, waiting.Id)).Code.Should().Be("FINANCE.EXPENSE_NOT_PENDING");
        (await RejectAsync(pharmacy.Owner, waiting.Id)).Code.Should().Be("FINANCE.EXPENSE_NOT_PENDING");
        (await _manager.PostAsync($"{Expenses}/{waiting.Id}/reverse", new { reason = "Entered twice" }, key: NewKey())).Code.Should().Be("FINANCE.EXPENSE_NOT_REVERSIBLE");
        (await ReportedAsync("2026-09-10")).Should().Be(0);
        (await SummaryAsync("2026-09-10")).Should().Be(0);
        (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl("expenses?from=2026-09-10&to=2026-09-10&status=Rejected"))).Status.Should().Be(400, "the report has only what counts");
        (await ToldAsync("EXPENSE_REJECTED", waiting.Id, _manager)).Should().Be(1);
        (await ApproveAsync(_accountant, Guid.NewGuid())).Code.Should().Be("FINANCE.EXPENSE_NOT_FOUND");
    }

    [Fact] // US-09-16-AC1, FR-09-036: money leaves a drawer after the approval, and it is the drawer of whoever recorded it
    public async Task A_drawer_pays_only_after_the_approval_and_needs_an_open_session_then()
    {
        var waiting = await RecordAsync(_manager, 200, "CashDrawer");
        waiting["cashSessionId"].ValueKind.Should().Be(JsonValueKind.Null);
        var other = await OpenAsync(pharmacy.Owner, 1000);
        (await ApproveAsync(pharmacy.Owner, waiting.Id)).Code.Should().Be("FINANCE.PAYER_SESSION_NOT_OPEN");
        var drawer = await OpenAsync(_manager, 150);
        (await ApproveAsync(pharmacy.Owner, waiting.Id)).Code.Should().Be("FINANCE.INSUFFICIENT_DRAWER_CASH");
        Status(await _manager.GetAsync($"{Expenses}/{waiting.Id}")).Should().Be("PendingApproval");
        (await drawer.LedgerSumAsync()).Should().Be(150);
        (await drawer.CloseAsync(150)).Status.Should().Be(200);

        var second = await OpenAsync(_manager, 300);
        var key = NewKey();
        var approved = await ApproveAsync(pharmacy.Owner, waiting.Id, key);

        approved.Status.Should().Be(200, approved.Text);
        approved["cashSessionId"].GetGuid().Should().Be(second.Id);
        (await ApproveAsync(pharmacy.Owner, waiting.Id, key)).Text.Should().Be(approved.Text, "a repeated request pays once");
        (await second.LedgerSumAsync()).Should().Be(100);
        (await other.LedgerSumAsync()).Should().Be(1000);
        var rejected = await RecordAsync(_manager, 130, "CashDrawer");
        (await RejectAsync(pharmacy.Owner, rejected.Id)).Status.Should().Be(200);
        (await second.LedgerSumAsync()).Should().Be(100);
    }

    [Fact] // US-09-16-AC1, BR-09-013: one decision, also when several people decide at once
    public async Task Of_simultaneous_decisions_one_counts()
    {
        var drawer = await OpenAsync(_manager, 1000);
        var waiting = await RecordAsync(_manager, 200, "CashDrawer");
        TestUser[] others = [pharmacy.Owner, _accountant, await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Accountant)];

        var answers = await Task.WhenAll(others.Select((u, i) => i % 2 == 0 ? ApproveAsync(u, waiting.Id) : RejectAsync(u, waiting.Id)).Append(ApproveAsync(_manager, waiting.Id)));

        answers.Count(a => a.Status == 200).Should().Be(1);
        answers[^1].Code.Should().Be("FINANCE.EXPENSE_SELF_APPROVAL_FORBIDDEN");
        answers[..^1].Where(a => a.Status != 200).Should().OnlyContain(a => a.Code == "FINANCE.EXPENSE_NOT_PENDING");
        var approved = Status(await _manager.GetAsync($"{Expenses}/{waiting.Id}")) == "Approved";
        (await drawer.LedgerSumAsync()).Should().Be(approved ? 800 : 1000);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE entity_id = @e AND type IN ('EXPENSE_APPROVED', 'EXPENSE_REJECTED')", ("e", waiting.Id))).Should().Be(1);
    }

    [Fact] // US-09-16-AC3, TS-09-089, SPEC-09 §10.2 rule 7
    public async Task Only_who_may_approve_decides_and_only_in_the_own_branch()
    {
        var waiting = await RecordAsync(_manager, 200);
        var recorder = await pharmacy.CustomUserAsync("finance.expenses.manage");
        (await ApproveAsync(recorder, waiting.Id)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await RejectAsync(recorder, waiting.Id)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var stranger = await pharmacy.UserAsync(SystemRoles.Manager, branches: pharmacy.OtherBranchId);
        (await ApproveAsync(stranger, waiting.Id)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await pharmacy.Owner.PostAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/expenses/{waiting.Id}/approve", key: NewKey())).Code.Should().Be("FINANCE.EXPENSE_NOT_FOUND");

        var approver = await pharmacy.CustomUserAsync("finance.expenses.approve");
        (await approver.GetAsync(Expenses + "?status=PendingApproval")).Status.Should().Be(200, "who decides must see it");
        (await approver.PostAsync(Expenses, new { }, key: NewKey())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await ApproveAsync(approver, waiting.Id)).Status.Should().Be(200);
    }

    [Fact] // US-09-16-AC2, VR-10-019, FR-09-038: without a limit nothing waits, and nothing changes
    public async Task Without_a_limit_every_expense_counts_at_once()
    {
        var waiting = await RecordAsync(_manager, 200);
        await pharmacy.SetAsync(Settings, Threshold, null!);
        var setting = (await pharmacy.Owner.GetAsync(Settings))["items"].EnumerateArray().Single(i => i.GetProperty("key").GetString() == Threshold);
        (setting.GetProperty("value").ValueKind, setting.GetProperty("inheritedValue").ValueKind).Should().Be((JsonValueKind.Null, JsonValueKind.Null), "the default is no limit");
        var drawer = await OpenAsync(_manager, 9000);

        Status(await RecordAsync(_manager, 8000, "CashDrawer")).Should().Be("Approved");

        (await drawer.LedgerSumAsync()).Should().Be(1000);
        Status(await _manager.GetAsync($"{Expenses}/{waiting.Id}")).Should().Be("PendingApproval", "what waits still needs a decision");
        foreach (var wrong in new object[] { "-1", "1.001", 125, "much" })
        {
            var refused = await pharmacy.Owner.PatchAsync(Settings, new { values = new Dictionary<string, object> { [Threshold] = wrong } }, (await pharmacy.Owner.GetAsync(Settings)).ETag);
            refused.FieldError(Threshold).Should().Be("SETTINGS.INVALID_VALUE");
        }

        var other = await pharmacy.Owner.PatchAsync(Settings, new { values = new Dictionary<string, object?> { ["ExpenseBackdateDays"] = null } }, (await pharmacy.Owner.GetAsync(Settings)).ETag);
        other.FieldError("ExpenseBackdateDays").Should().Be("SETTINGS.INVALID_VALUE", "only an optional setting can be empty");
    }

    [Fact] // BR-09-011, BR-09-013: also for whoever writes to the database directly
    public async Task The_database_allows_only_a_decision_by_somebody_else()
    {
        var waiting = (await RecordAsync(_manager, 200)).Id;
        foreach (var sql in new[]
        {
            "UPDATE finance.expenses SET status = 'Approved' WHERE id = @e", "UPDATE finance.expenses SET amount = 1 WHERE id = @e", "DELETE FROM finance.expenses WHERE id = @e",
            "UPDATE finance.expenses SET status = 'Approved', approved_at = now(), approved_by = recorded_by, approved_by_name = 'x' WHERE id = @e",
        })
        {
            await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("e", waiting))).Should().ThrowAsync<PostgresException>();
        }
    }
}
