using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Sales.Domain;
using static Pharmacy.IntegrationTests.CashDrawer;

namespace Pharmacy.IntegrationTests;

/// <summary>Blind close, Z-report and forced close (US-06-10, US-06-11).</summary>
public sealed class CashSessionClosingTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string NotOpen = "SALES.CASH_SESSION_NOT_OPEN";

    private Task<TestUser> CashierAsync() => pharmacy.UserAsync(SystemRoles.Cashier);

    private Task<TestUser> ManagerAsync() => pharmacy.UserAsync(SystemRoles.Manager);

    private Task<string> StatusAsync(CashDrawer drawer) => pharmacy.ScalarAsync<string>("SELECT status FROM sales.cash_sessions WHERE id = @s", ("s", drawer.Id));

    private static Task<List<JsonElement>> VariancesAsync(TestUser user, CashDrawer drawer) => NoticesAsync(user, drawer, "CASH_VARIANCE_ABOVE_THRESHOLD");

    private static async Task<List<JsonElement>> NoticesAsync(TestUser user, CashDrawer drawer, string type)
        => [.. (await user.GetAsync("/api/v1/notifications?limit=100"))["items"].EnumerateArray()
            .Where(n => n.GetProperty("type").GetString() == type && n.GetProperty("entity").GetProperty("id").GetGuid() == drawer.Id)];

    /// <summary>The session of US-06-10-AC1, with 1,826.03 expected.</summary>
    private async Task<CashDrawer> BusyDrawerAsync(TestUser manager)
    {
        var drawer = await OpenAsync(await CashierAsync(), 500);
        (await drawer.SellAsync(1861.59m)).IsSuccess.Should().BeTrue();
        await drawer.SellAsync(61.59m, CashMovementType.SaleVoid);
        await drawer.SellAsync(73.97m, CashMovementType.RefundCash);
        await drawer.MoveAsync(manager, "CashIn", 200);
        await drawer.MoveAsync(manager, "CashOut", 600);
        return drawer;
    }

    [Fact] // US-06-10-AC1, cash figures of US-06-10-AC5, TS-06-052
    public async Task Closing_compares_the_count_with_the_ledger_and_gives_the_z_report()
    {
        var manager = await ManagerAsync();
        var drawer = await BusyDrawerAsync(manager);

        var closed = await drawer.CloseAsync(1824.03m);

        closed.Status.Should().Be(200);
        closed["status"].GetString().Should().Be("Closed");
        var closing = closed["closing"];
        closing.GetProperty("type").GetString().Should().Be("Normal");
        closing.GetProperty("expectedCash").GetDecimal().Should().Be(1826.03m);
        closing.GetProperty("variance").GetDecimal().Should().Be(-2.00m);
        closing.GetProperty("closedByUserId").GetGuid().Should().Be(drawer.User.Id);
        (await pharmacy.AuditCountAsync("SALES.CASH_SESSION_CLOSED", drawer.Id)).Should().Be(1);
        (await VariancesAsync(manager, drawer)).Should().BeEmpty("2.00 is within the tolerance");

        var report = await drawer.User.GetAsync($"{drawer.Url}/report");
        report["type"].GetString().Should().Be("Z");
        report["final"].GetBoolean().Should().BeTrue();
        string[] figures = ["openingFloat", "cashSales", "cashVoids", "cashRefunds", "cashIn", "cashOut", "expectedCash"];
        figures.Select(f => report[f].GetDecimal())
            .Should().Equal(500m, 1861.59m, 61.59m, 73.97m, 200m, 600m, 1826.03m);
        report["session"].GetProperty("closing").GetProperty("countedCash").GetDecimal().Should().Be(1824.03m);
        (await manager.GetAsync($"{drawer.Url}/report")).Text.Should().Be(report.Text, "a Z-report never changes (BR-09-010)");
    }

    [Fact] // US-06-10-AC3, TS-06-054
    public async Task A_variance_above_the_tolerance_needs_a_note_and_notifies_the_managers()
    {
        var manager = await ManagerAsync();
        var drawer = await BusyDrawerAsync(manager);

        var refused = await drawer.CloseAsync(1800.00m);
        refused.Status.Should().Be(422);
        refused.Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        refused.Text.Should().NotContainAny("26.03", "1826");
        (await drawer.CloseAsync(1800.00m, "abc")).Status.Should().Be(400);
        (await StatusAsync(drawer)).Should().Be("Open");
        (await VariancesAsync(manager, drawer)).Should().BeEmpty();

        var closed = await drawer.CloseAsync(1800.00m, "Gave wrong change");

        closed["closing"].GetProperty("variance").GetDecimal().Should().Be(-26.03m);
        closed["closing"].GetProperty("varianceNote").GetString().Should().Be("Gave wrong change");
        var parameters = (await VariancesAsync(manager, drawer)).Should().ContainSingle().Subject.GetProperty("parameters");
        parameters.GetProperty("variance").GetDecimal().Should().Be(-26.03m);
        parameters.GetProperty("cashierName").GetString().Should().Be("Test CASHIER");
    }

    [Fact] // US-10-10-AC1: the owner may ask to hear of large differences only; the note stays required above the tolerance
    public async Task The_notification_threshold_can_be_higher_than_the_tolerance()
    {
        const string settings = "/api/v1/settings/organization";
        async Task SetAsync(string value) => (await pharmacy.Owner.PatchAsync(settings, new { values = new Dictionary<string, object> { ["CashVarianceNotificationThreshold"] = value } }, (await pharmacy.Owner.GetAsync(settings)).ETag)).Status.Should().Be(200);
        var manager = await ManagerAsync();
        var (quiet, loud) = (await BusyDrawerAsync(manager), await BusyDrawerAsync(manager));
        await SetAsync("50.00");
        try
        {
            (await quiet.CloseAsync(1800.00m)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
            (await quiet.CloseAsync(1776.03m, "Gave wrong change")).Status.Should().Be(200);
            (await loud.CloseAsync(1776.02m, "Gave wrong change")).Status.Should().Be(200);
        }
        finally
        {
            await SetAsync("0.00");
        }

        (await VariancesAsync(manager, quiet)).Should().BeEmpty("50.00 is not above 50.00");
        (await VariancesAsync(manager, loud)).Should().ContainSingle();
    }

    private Task<long> RefusedCountsAsync(CashDrawer drawer) => pharmacy.AuditCountAsync("SALES.CASH_COUNT_REFUSED", drawer.Id);

    [Fact] // US-06-10-AC8, FR-06-024, TS-06-179
    public async Task Every_refused_count_is_recorded_and_shown_to_the_manager()
    {
        var manager = await ManagerAsync();
        var drawer = await BusyDrawerAsync(manager);
        var before = (await drawer.User.GetAsync(drawer.Url)).Text;

        var refused = await drawer.CloseAsync(1800.00m);
        (await drawer.CloseAsync(1821.02m)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED", "5.01 is above the tolerance");
        refused.Text.Should().NotContainAny("26.03", "1826", "1800", "refusedCounts");

        // Not a count of this drawer, or no count at all.
        (await drawer.CloseAsync(1800.00m, "abc")).Status.Should().Be(400);
        (await drawer.CloseAsync(1800.00m, denominations: new[] { new { denomination = 200, count = 1 } })).Code.Should().Be("SALES.CASH_COUNT_INVALID");
        (await drawer.CloseAsync(1800.00m, by: await CashierAsync())).Code.Should().Be("SALES.CASH_SESSION_NOT_OWNED");
        (await drawer.CloseAsync(1800.00m, by: await pharmacy.UserAsync(SystemRoles.Accountant))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        (await StatusAsync(drawer)).Should().Be("Open");
        (await RefusedCountsAsync(drawer)).Should().Be(2);
        var entries = await pharmacy.ScalarAsync<string>(
            "SELECT string_agg(after_json::text, ' ' ORDER BY occurred_at) FROM platform.audit_logs WHERE action = 'SALES.CASH_COUNT_REFUSED' AND entity_id = @s AND actor_user_id = @u AND branch_id = @b",
            ("s", drawer.Id), ("u", drawer.User.Id), ("b", drawer.BranchId));
        entries.Should().ContainAll("1800.00", "1821.02").And.NotContainAny("expected", "variance", "1826.03", "26.03");
        (await manager.GetAsync(drawer.Url))["refusedCounts"].GetInt32().Should().Be(2);
        (await manager.GetAsync($"{Sessions(drawer.BranchId)}?userId={drawer.User.Id}"))["items"][0].GetProperty("refusedCounts").GetInt32().Should().Be(2);
        (await drawer.User.GetAsync(drawer.Url)).Text.Should().Be(before.Replace("\"refusedCounts\":0", "\"refusedCounts\":2", StringComparison.Ordinal), "nothing else is told to the cashier");

        (await drawer.CloseAsync(1821.03m)).Status.Should().Be(200, "5.00 is within the tolerance");
        (await drawer.CloseAsync(1.00m)).Code.Should().Be(NotOpen);

        (await RefusedCountsAsync(drawer)).Should().Be(2);
        (await manager.GetAsync($"{drawer.Url}/report"))["session"].GetProperty("refusedCounts").GetInt32().Should().Be(2);
        foreach (var sql in new[] { "UPDATE sales.refused_cash_counts SET counted_cash = 1 WHERE cash_session_id = @s", "DELETE FROM sales.refused_cash_counts WHERE cash_session_id = @s" })
        {
            await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("s", drawer.Id))).Should().ThrowAsync<PostgresException>(sql);
        }
    }

    [Fact] // US-06-10-AC8, API-DESIGN §9
    public async Task A_repeated_refused_count_is_one_attempt_and_blocks_nothing()
    {
        var (manager, drawer, key) = (await ManagerAsync(), await OpenAsync(await CashierAsync(), 100), NewKey());
        Task<ApiResponse> CountAsync(decimal countedCash) => drawer.User.PostAsync($"{drawer.Url}/close", new { countedCash }, key: key);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CountAsync(90)));

        answers.Should().OnlyContain(a => a.Code == "SALES.VARIANCE_REASON_REQUIRED");
        (await CountAsync(90)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        (await RefusedCountsAsync(drawer)).Should().Be(1);
        (await CountAsync(91)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        (await RefusedCountsAsync(drawer)).Should().Be(2, "another amount is another attempt, also with the key of the first one");

        // The count was right and a movement was missing: the same request closes the session now.
        (await drawer.MoveAsync(manager, "CashOut", 10)).Status.Should().Be(201);
        var closed = await CountAsync(90);
        closed.Status.Should().Be(200, closed.Text);
        closed["refusedCounts"].GetInt32().Should().Be(2);
        (await CountAsync(90)).Text.Should().Be(closed.Text);
    }

    [Fact] // US-06-11-AC2, US-06-10-AC8
    public async Task A_refused_count_of_a_forced_close_is_recorded_for_the_manager_who_counted()
    {
        var (manager, drawer) = (await ManagerAsync(), await OpenAsync(await CashierAsync(), 1250));

        (await drawer.ForceCloseAsync(manager, 1200)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");

        (await pharmacy.ScalarAsync<Guid>("SELECT actor_user_id FROM platform.audit_logs WHERE action = 'SALES.CASH_COUNT_REFUSED' AND entity_id = @s", ("s", drawer.Id))).Should().Be(manager.Id);
        (await drawer.ForceCloseAsync(manager, 1200, varianceNote: "Drawer was left open"))["refusedCounts"].GetInt32().Should().Be(1);
    }

    [Fact] // US-06-10-AC4, VR-06-024, TS-06-055
    public async Task The_denominations_must_match_the_counted_cash()
    {
        var drawer = await OpenAsync(await CashierAsync(), 1824);
        var denominations = new object[] { new { denomination = 200, count = 9 }, new { denomination = 10, count = 2 }, new { denomination = 1, count = 4 }, new { denomination = 0.25, count = 0 } };

        foreach (var counted in new decimal?[] { 1824.03m, -1m, null })
        {
            var refused = await drawer.CloseAsync(counted, denominations: denominations);
            refused.Status.Should().Be(422);
            refused.Code.Should().Be("SALES.CASH_COUNT_INVALID");
        }

        var closed = await drawer.CloseAsync(1824.00m, denominations: denominations);
        closed.Status.Should().Be(200);
        closed["closing"].GetProperty("denominations").GetArrayLength().Should().Be(4);
    }

    [Fact] // US-06-10-AC6, TS-06-057: the sale has the lock, the close waits and includes it
    public async Task Closing_waits_for_a_running_sale_and_includes_it()
    {
        var drawer = await OpenAsync(await CashierAsync(), 100);
        Task<ApiResponse>? close = null;

        var sale = await drawer.SellAsync(50, whileLocked: async () =>
        {
            close = drawer.CloseAsync(150);
            await Task.Delay(400);
            close.IsCompleted.Should().BeFalse("the sale still holds the session");
        });

        sale.IsSuccess.Should().BeTrue();
        (await close!)["closing"].GetProperty("expectedCash").GetDecimal().Should().Be(150m);
    }

    [Fact] // US-06-10-AC6, TS-06-057
    public async Task Sales_that_race_with_the_close_are_either_included_or_refused()
    {
        for (var round = 0; round < 5; round++)
        {
            var drawer = await OpenAsync(await CashierAsync(), 100);

            var sales = Enumerable.Range(0, 10).Select(i => Task.Run(async () =>
            {
                await Task.Delay(i * 5);
                return await drawer.SellAsync(10);
            })).ToList();
            await Task.Delay(round * 10);
            var close = await drawer.CloseAsync(100, "Racing with sales");
            var results = await Task.WhenAll(sales);

            close.Status.Should().Be(200);
            results.Should().NotContain(r => !r.IsSuccess && r.Error!.Code != NotOpen);
            var expected = 100m + (10m * results.Count(r => r.IsSuccess));
            close["closing"].GetProperty("expectedCash").GetDecimal().Should().Be(expected);
            (await drawer.LedgerSumAsync()).Should().Be(expected, "nothing was added after the close");
        }
    }

    [Fact] // US-06-10-AC6, BR-G-26
    public async Task A_closed_session_is_final()
    {
        var drawer = await OpenAsync(await CashierAsync(), 100);
        (await drawer.CloseAsync(100)).Status.Should().Be(200);

        (await drawer.SellAsync(10)).Error!.Code.Should().Be(NotOpen);
        (await drawer.SellAsync(10, CashMovementType.RefundCash)).Error!.Code.Should().Be(NotOpen);
        (await drawer.CloseAsync(100)).Code.Should().Be(NotOpen);
        foreach (var sql in new[] { "UPDATE sales.cash_sessions SET variance_note = 'x' WHERE id = @s", "UPDATE sales.cash_sessions SET status = 'Open' WHERE id = @s", "DELETE FROM sales.cash_sessions WHERE id = @s" })
        {
            var change = () => pharmacy.ExecuteAsync(sql, ("s", drawer.Id));
            (await change.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23001", sql);
        }
    }

    [Fact] // API-DESIGN §9
    public async Task A_repeated_close_with_the_same_key_gives_the_same_answer()
    {
        var (drawer, key) = (await OpenAsync(await CashierAsync(), 100), NewKey());

        var first = await drawer.User.PostAsync($"{drawer.Url}/close", new { countedCash = 98.50 }, key: key);
        var second = await drawer.User.PostAsync($"{drawer.Url}/close", new { countedCash = 98.50 }, key: key);

        first.Status.Should().Be(200);
        second.Status.Should().Be(200);
        second.Text.Should().Be(first.Text);
        (await drawer.User.PostAsync($"{drawer.Url}/close", new { countedCash = 98.50 })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
    }

    [Fact] // US-06-10-AC7, TS-06-058 (the generated matrix covers roles and branches)
    public async Task Only_the_owner_closes_sells_from_and_reads_a_session()
    {
        var colleague = await CashierAsync();
        var drawer = await OpenAsync(await CashierAsync(), 100);

        var refused = await drawer.CloseAsync(100, by: colleague);
        refused.Status.Should().Be(403);
        refused.Code.Should().Be("SALES.CASH_SESSION_NOT_OWNED");
        (await drawer.CloseAsync(100, by: await ManagerAsync())).Code.Should().Be("SALES.CASH_SESSION_NOT_OWNED", "a manager uses force-close");
        (await drawer.SellAsync(10, by: colleague)).Error!.Code.Should().Be("SALES.CASH_SESSION_NOT_OWNED");

        await drawer.CloseAsync(100);
        (await colleague.GetAsync(drawer.Url)).Code.Should().Be("SALES.CASH_SESSION_NOT_OWNED");
        (await colleague.GetAsync($"{drawer.Url}/report")).Code.Should().Be("SALES.CASH_SESSION_NOT_OWNED");
        (await colleague.PostAsync($"{Sessions(pharmacy.BranchId)}/{Guid.NewGuid()}/close", new { countedCash = 1 }, key: NewKey())).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-06-11-AC1, TS-06-060
    public async Task A_manager_closes_the_session_of_a_cashier_who_left()
    {
        var (cashier, manager) = (await CashierAsync(), await ManagerAsync());
        var drawer = await OpenAsync(cashier, 1250);

        var closed = await drawer.ForceCloseAsync(manager, 1250.00m);

        closed.Status.Should().Be(200);
        var closing = closed["closing"];
        closing.GetProperty("type").GetString().Should().Be("Forced");
        closing.GetProperty("closedByUserId").GetGuid().Should().Be(manager.Id);
        closing.GetProperty("variance").GetDecimal().Should().Be(0m);
        closing.GetProperty("forceCloseReason").GetString().Should().Be("Cashier left at end of shift");
        (await pharmacy.AuditCountAsync("SALES.CASH_SESSION_FORCE_CLOSED", drawer.Id)).Should().Be(1);
        var notice = (await NoticesAsync(cashier, drawer, "CASH_SESSION_FORCE_CLOSED")).Should().ContainSingle().Subject;
        notice.GetProperty("parameters").GetProperty("managerName").GetString().Should().Be("Test MANAGER");
        (await NoticesAsync(manager, drawer, "CASH_SESSION_FORCE_CLOSED")).Should().BeEmpty("only the owner of the session is told");
        await OpenAsync(cashier); // the next shift can start
    }

    [Fact] // US-06-11-AC2/AC4 and authorization rules, TS-06-061, TS-06-063
    public async Task A_forced_close_needs_a_reason_and_follows_the_variance_rules()
    {
        var manager = await ManagerAsync();
        var drawer = await OpenAsync(await CashierAsync(), 1250);

        (await drawer.ForceCloseAsync(manager, 1250, "Short"))["errors"].GetProperty("reason")[0].GetString().Should().Be("SALES.REASON_REQUIRED");
        (await drawer.ForceCloseAsync(manager, 1200)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        var closed = await drawer.ForceCloseAsync(manager, 1200, varianceNote: "Drawer was left open");
        closed["closing"].GetProperty("variance").GetDecimal().Should().Be(-50m);
        (await VariancesAsync(manager, drawer)).Should().ContainSingle();

        var own = await OpenAsync(manager);
        var refused = await own.ForceCloseAsync(manager, 0);
        refused.Status.Should().Be(400);
        refused.Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await StatusAsync(own)).Should().Be("Open");
    }

    [Fact] // an owner closing the own session is no news to them
    public async Task A_normal_close_sends_no_notice()
    {
        var drawer = await OpenAsync(await CashierAsync());

        (await drawer.CloseAsync(0)).Status.Should().Be(200);

        (await NoticesAsync(drawer.User, drawer, "CASH_SESSION_FORCE_CLOSED")).Should().BeEmpty();
    }

    [Fact] // SPEC-06 §13 case 24, OD-06-12
    public async Task Managers_are_reminded_once_a_day_of_a_session_that_stays_open()
    {
        var manager = await ManagerAsync();
        var otherBranch = await pharmacy.UserAsync(SystemRoles.Manager, branches: pharmacy.OtherBranchId);
        var (forgotten, recent, closed) = (await OpenAsync(await CashierAsync()), await OpenAsync(await CashierAsync()), await OpenAsync(await CashierAsync()));
        await closed.CloseAsync(0);
        Task OpenedAsync(CashDrawer drawer, string ago) => pharmacy.ExecuteAsync("UPDATE sales.cash_sessions SET opened_at = now() - @t::interval WHERE id = @s AND status = 'Open'", ("t", ago), ("s", drawer.Id));
        await OpenedAsync(forgotten, "24 hours 1 minute");
        await OpenedAsync(recent, "23 hours 50 minutes");
        var job = pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == "sales.open-session-notice");
        Task<List<JsonElement>> RemindersAsync(TestUser user, CashDrawer drawer) => NoticesAsync(user, drawer, "CASH_SESSION_STILL_OPEN");

        await job.RunAsync(CancellationToken.None);
        await job.RunAsync(CancellationToken.None);

        var notice = (await RemindersAsync(manager, forgotten)).Should().ContainSingle().Subject;
        notice.GetProperty("parameters").GetProperty("cashierName").GetString().Should().Be("Test CASHIER");
        (await RemindersAsync(manager, recent)).Should().BeEmpty();
        (await RemindersAsync(manager, closed)).Should().BeEmpty();
        (await RemindersAsync(otherBranch, forgotten)).Should().BeEmpty();
        (await RemindersAsync(forgotten.User, forgotten)).Should().BeEmpty();

        await pharmacy.ExecuteAsync("UPDATE platform.notification_dedup SET last_created_at = last_created_at - interval '1 day' WHERE dedup_key LIKE 'CASH_SESSION_STILL_OPEN:%'");
        await job.RunAsync(CancellationToken.None);
        (await RemindersAsync(manager, forgotten)).Should().HaveCount(2);
        (await StatusAsync(forgotten)).Should().Be("Open", "it is not closed by itself");
    }

    [Fact] // US-06-11-AC3, TS-06-062
    public async Task Of_a_close_and_a_forced_close_at_the_same_time_one_wins()
    {
        var manager = await ManagerAsync();
        for (var round = 0; round < 5; round++)
        {
            var drawer = await OpenAsync(await CashierAsync(), 100);

            var responses = await Task.WhenAll(drawer.CloseAsync(100), drawer.ForceCloseAsync(manager, 99));

            responses.Select(r => r.Status).Should().BeEquivalentTo([200, 409]);
            responses.Single(r => r.Status == 409).Code.Should().Be(NotOpen);
            var winner = responses.Single(r => r.Status == 200)["closing"].GetProperty("type").GetString();
            (await pharmacy.ScalarAsync<string>("SELECT closing_type FROM sales.cash_sessions WHERE id = @s", ("s", drawer.Id))).Should().Be(winner);
        }
    }
}
