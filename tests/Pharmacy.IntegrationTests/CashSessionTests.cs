using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.CashDrawer;

namespace Pharmacy.IntegrationTests;

/// <summary>Opening, cash in/out, the X-report and the list (US-06-08, US-06-09, US-06-10-AC2).</summary>
public sealed class CashSessionTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private string Url => Sessions(pharmacy.BranchId);

    private Task<TestUser> CashierAsync() => pharmacy.UserAsync(SystemRoles.Cashier);

    private Task<TestUser> ManagerAsync() => pharmacy.UserAsync(SystemRoles.Manager);

    [Fact] // US-06-08-AC1, TS-06-041
    public async Task Opening_a_session_records_the_float_as_the_first_movement()
    {
        var cashier = await CashierAsync();

        var opened = await cashier.PostAsync(Url, new { openingFloat = 500.00m }, key: NewKey());

        opened.Status.Should().Be(201);
        opened["status"].GetString().Should().Be("Open");
        opened["userId"].GetGuid().Should().Be(cashier.Id);
        opened["openingFloat"].GetDecimal().Should().Be(500m);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")).DateTime);
        opened["openingBusinessDate"].GetString().Should().Be(today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        (await pharmacy.ScalarAsync<decimal>("SELECT amount FROM sales.cash_movements WHERE cash_session_id = @s AND type = 'OpeningFloat'", ("s", opened.Id))).Should().Be(500m);
        (await pharmacy.AuditCountAsync("SALES.CASH_SESSION_OPENED", opened.Id)).Should().Be(1);
    }

    [Fact] // US-06-08-AC2, TS-06-042
    public async Task A_user_has_one_open_session_per_branch()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.BranchId, pharmacy.OtherBranchId);
        await OpenAsync(cashier);

        var second = await cashier.PostAsync(Url, new { openingFloat = 0 }, key: NewKey());
        var elsewhere = await cashier.PostAsync(Sessions(pharmacy.OtherBranchId), new { openingFloat = 0 }, key: NewKey());

        second.Status.Should().Be(409);
        second.Code.Should().Be("SALES.CASH_SESSION_ALREADY_OPEN");
        elsewhere.Status.Should().Be(201);
        (await cashier.GetAsync($"{Url}/{elsewhere.Id}")).Status.Should().Be(404, "the session belongs to the other branch");
    }

    [Fact] // US-06-08-AC3, TS-06-043
    public async Task Of_simultaneous_opens_exactly_one_succeeds()
    {
        var cashier = await CashierAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => cashier.PostAsync(Url, new { openingFloat = 100 }, key: NewKey())));

        responses.Count(r => r.Status == 201).Should().Be(1);
        responses.Where(r => r.Status != 201).Should().OnlyContain(r => r.Status == 409 && r.Code == "SALES.CASH_SESSION_ALREADY_OPEN");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM sales.cash_movements WHERE user_id = @u", ("u", cashier.Id))).Should().Be(1);
    }

    [Fact] // US-06-08-AC5 and error scenarios, VR-06-021
    public async Task An_invalid_float_or_a_missing_key_opens_nothing()
    {
        var cashier = await CashierAsync();
        foreach (var amount in new decimal?[] { -1.00m, 100000.01m, 10.005m, null })
        {
            var refused = await cashier.PostAsync(Url, new { openingFloat = amount }, key: NewKey());
            refused.Status.Should().Be(400);
            refused.Code.Should().Be("COMMON.VALIDATION_FAILED");
        }

        (await cashier.PostAsync(Url, new { openingFloat = 1 })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await cashier.GetAsync($"{Url}/current")).Status.Should().Be(404);
    }

    [Fact] // US-06-10-AC2, TS-06-053
    public async Task The_owner_of_an_open_session_never_sees_the_expected_cash()
    {
        var (cashier, manager) = (await CashierAsync(), await ManagerAsync());
        var drawer = await OpenAsync(cashier, 500);
        await drawer.SellAsync(120.50m);

        var current = await cashier.GetAsync($"{Url}/current");
        current.Id.Should().Be(drawer.Id);
        foreach (var answer in new[] { current, await cashier.GetAsync(drawer.Url), await manager.GetAsync(drawer.Url), await manager.GetAsync($"{Url}?userId={cashier.Id}") })
        {
            answer.Status.Should().Be(200);
            answer.Text.Should().NotContainAny("closing", "expected", "variance", "620.5", "120.5");
        }

        (await cashier.GetAsync($"{drawer.Url}/report")).Status.Should().Be(403);

        var report = await manager.GetAsync($"{drawer.Url}/report");
        report["type"].GetString().Should().Be("X");
        report["final"].GetBoolean().Should().BeFalse();
        report["cashSales"].GetDecimal().Should().Be(120.50m);
        report["expectedCash"].GetDecimal().Should().Be(620.50m);
        report.Text.Should().NotContain("countedCash");
    }

    [Fact] // SPEC-06 §11 rule 4: the count is blind for every owner
    public async Task A_manager_gets_no_x_report_of_their_own_session()
    {
        var manager = await ManagerAsync();
        var own = await OpenAsync(manager, 100);

        (await manager.GetAsync($"{own.Url}/report")).Status.Should().Be(403);
        (await own.CloseAsync(100)).Status.Should().Be(200);
        (await manager.GetAsync($"{own.Url}/report"))["type"].GetString().Should().Be("Z");
    }

    [Fact] // US-06-09-AC1/AC2/AC3, TS-06-047, TS-06-048
    public async Task Cash_in_and_out_change_the_expected_cash_up_to_what_is_available()
    {
        var manager = await ManagerAsync();
        var drawer = await OpenAsync(await CashierAsync(), 500);

        var cashIn = await drawer.MoveAsync(manager, "CashIn", 200, "FloatTopUp");
        cashIn.Status.Should().Be(201);
        cashIn["amount"].GetDecimal().Should().Be(200m);
        cashIn.Body.EnumerateObject().Where(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.Number).Select(p => p.Value.GetDecimal())
            .Should().NotContain(700m, "the count is blind, so no answer shows the expected cash");
        (await pharmacy.AuditCountAsync("FINANCE.CASH_MOVEMENT_RECORDED", cashIn.Id)).Should().Be(1);
        (await drawer.LedgerSumAsync()).Should().Be(700m);

        (await drawer.MoveAsync(manager, "CashOut", 600, "BankDeposit"))["amount"].GetDecimal().Should().Be(-600m);
        (await drawer.LedgerSumAsync()).Should().Be(100m);

        var tooMuch = await drawer.MoveAsync(manager, "CashOut", 100.01m);
        tooMuch.Status.Should().Be(422);
        tooMuch.Code.Should().Be("SALES.CASH_OUT_EXCEEDS_AVAILABLE");
        (await drawer.LedgerSumAsync()).Should().Be(100m);
        (await drawer.MoveAsync(manager, "CashOut", 100)).Status.Should().Be(201);
    }

    [Fact] // US-06-09 edge cases, TS-06-049
    public async Task Parallel_cash_outs_and_refunds_never_take_more_than_there_is()
    {
        var manager = await ManagerAsync();
        var drawer = await OpenAsync(await CashierAsync(), 300);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => drawer.MoveAsync(manager, "CashOut", 100)));

        responses.Count(r => r.Status == 201).Should().Be(3);
        responses.Count(r => r.Code == "SALES.CASH_OUT_EXCEEDS_AVAILABLE").Should().Be(5);
        (await drawer.LedgerSumAsync()).Should().Be(0m);

        // A refund that has the lock is seen by the cash out that waits for it.
        await drawer.MoveAsync(manager, "CashIn", 100);
        Task<ApiResponse>? cashOut = null;
        await drawer.SellAsync(60, Modules.Sales.Domain.CashMovementType.RefundCash, async () =>
        {
            cashOut = drawer.MoveAsync(manager, "CashOut", 60);
            await Task.Delay(300);
            cashOut.IsCompleted.Should().BeFalse();
        });
        (await cashOut!).Code.Should().Be("SALES.CASH_OUT_EXCEEDS_AVAILABLE");
    }

    [Fact] // US-06-09 edge case, API-DESIGN §9
    public async Task A_repeated_request_is_recorded_once()
    {
        var (manager, key) = (await ManagerAsync(), NewKey());
        var drawer = await OpenAsync(await CashierAsync());

        var first = await drawer.MoveAsync(manager, "CashIn", 50, key: key);
        var second = await drawer.MoveAsync(manager, "CashIn", 50, key: key);

        second.Status.Should().Be(201);
        second.Text.Should().Be(first.Text);
        (await drawer.LedgerSumAsync()).Should().Be(50m);
    }

    [Fact] // US-06-09-AC4/AC5 and error scenarios, TS-06-050, TS-06-051 (the generated matrix covers roles and branches)
    public async Task Cash_in_and_out_need_valid_input_and_an_open_session()
    {
        var manager = await ManagerAsync();
        var drawer = await OpenAsync(await CashierAsync());

        var invalid = await drawer.MoveAsync(manager, "SaleCash", 0, "Gift", "abc");
        invalid.Status.Should().Be(400);
        invalid["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("type", "amount", "reasonCategory", "note");
        (await manager.PostAsync($"{Url}/{Guid.NewGuid()}/movements", new { type = "CashIn", amount = 1, reasonCategory = "Other", note = "Coins" }, key: NewKey())).Code.Should().Be("COMMON.NOT_FOUND");
        (await manager.PostAsync($"{drawer.Url}/movements", new { type = "CashIn" })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");

        await drawer.CloseAsync(0);
        var closed = await drawer.MoveAsync(manager, "CashIn", 1);
        closed.Status.Should().Be(409);
        closed.Code.Should().Be("SALES.CASH_SESSION_NOT_OPEN");
    }

    [Fact] // SPEC-06 §10: session list
    public async Task A_manager_finds_sessions_by_status_user_and_date()
    {
        var (cashier, manager) = (await CashierAsync(), await ManagerAsync());
        var first = await OpenAsync(cashier, 10);
        await first.CloseAsync(10);
        var second = await OpenAsync(cashier, 20);

        (await IdsAsync("")).Should().Equal(second.Id, first.Id);
        (await IdsAsync("&status=Open")).Should().Equal(second.Id);
        (await IdsAsync("&status=Closed")).Should().Equal(first.Id);
        (await IdsAsync("&from=2020-01-01&to=2020-12-31")).Should().BeEmpty();
        var page = await manager.GetAsync($"{Url}?userId={cashier.Id}&pageSize=1");
        page["totalCount"].GetInt32().Should().Be(2);
        page["items"].GetArrayLength().Should().Be(1);

        (await manager.GetAsync($"{Url}?status=Busy")).Status.Should().Be(400);
        (await manager.GetAsync($"{Url}?from=2026-02-01&to=2026-01-01")).Status.Should().Be(400);

        async Task<List<Guid>> IdsAsync(string filter)
            => [.. (await manager.GetAsync($"{Url}?userId={cashier.Id}{filter}"))["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    [Fact] // BR-G-25: the ledger is protected in the database, not only in the code
    public async Task Movements_cannot_be_changed_or_deleted()
    {
        var drawer = await OpenAsync(await CashierAsync(), 10);
        foreach (var sql in new[] { "UPDATE sales.cash_movements SET amount = 1 WHERE cash_session_id = @s", "DELETE FROM sales.cash_movements WHERE cash_session_id = @s", "TRUNCATE sales.cash_movements" })
        {
            var change = () => pharmacy.ExecuteAsync(sql, ("s", drawer.Id));
            (await change.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("23001", sql);
        }
    }

    [Fact] // US-02-06-AC4 with the real check
    public async Task The_time_zone_of_a_branch_cannot_change_while_a_session_is_open()
    {
        var branch = await pharmacy.Owner.PostAsync("/api/v1/branches", Body("Africa/Cairo"));
        var url = Sessions(branch.Id);
        var session = await pharmacy.Owner.PostAsync(url, new { openingFloat = 0 }, key: NewKey());

        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{branch.Id}", Body("Europe/London"), branch.ETag)).Code.Should().Be("ORG.TIME_ZONE_CHANGE_BLOCKED");

        (await pharmacy.Owner.PostAsync($"{url}/{session.Id}/close", new { countedCash = 0 }, key: NewKey())).Status.Should().Be(200);
        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{branch.Id}", Body("Europe/London"), branch.ETag)).Status.Should().Be(200);

        static object Body(string timeZone)
            => new { code = "CASH01", nameAr = "فرع الخزينة", nameEn = "Cash branch", governorate = "Alexandria", city = "Alexandria", addressLine = "5 El Horreya Road", phone = "+2034440000", timeZone };
    }
}
