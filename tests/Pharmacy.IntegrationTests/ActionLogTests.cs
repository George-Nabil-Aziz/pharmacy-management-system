using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.ActionLog;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>The log of what users try to change (US-10-06).</summary>
public sealed class ActionLogTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Activity = "/api/v1/audit/activity";

    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private Task<long> CountAsync(string where, Guid user) => pharmacy.ScalarAsync<long>($"SELECT count(*) FROM platform.api_action_logs WHERE user_id = @u AND {where}", ("u", user));

    /// <summary>Waits for the writer, at most the ten seconds of US-10-06-AC1.</summary>
    private async Task<bool> AppearsAsync(string where, Guid user)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await CountAsync(where, user) > 0)
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private Task InsertAsync(Guid organization, Guid? branch, Guid user, DateTimeOffset at, string route = "/api/v1/test", int status = 200)
        => pharmacy.ExecuteAsync("""
            SELECT platform.ensure_action_log_month(@at);
            INSERT INTO platform.api_action_logs (id, occurred_at, organization_id, branch_id, user_id, method, route_template, status_code, duration_ms, correlation_id)
            VALUES (gen_random_uuid(), @at, @o, @b, @u, 'POST', @route, @status, 5, 'test')
            """, ("at", at.UtcDateTime), ("o", organization), ("b", (object?)branch ?? DBNull.Value), ("u", user), ("route", route), ("status", status));

    [Fact] // US-10-06-AC1, TS-10-035
    public async Task A_change_is_logged_with_its_route_and_without_its_content()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        var opened = await cashier.PostAsync($"/api/v1/branches/{pharmacy.BranchId}/cash-sessions?note=secret-in-query", new { openingFloat = 123.45 }, key: Guid.NewGuid().ToString());

        opened.Status.Should().Be(201, opened.Text);
        (await AppearsAsync("status_code = 201", cashier.Id)).Should().BeTrue("within ten seconds");
        (await pharmacy.ScalarAsync<string>("""
            SELECT concat_ws(' ', method, route_template, organization_id, branch_id, duration_ms BETWEEN 0 AND 60000, length(correlation_id) > 10, ip_address IS NOT NULL) FROM platform.api_action_logs WHERE user_id = @u
            """, ("u", cashier.Id))).Should().Be($"POST /api/v1/branches/{{branchId}}/cash-sessions {pharmacy.OrganizationId} {pharmacy.BranchId} t t f"); // the test server has no address
        var row = await pharmacy.ScalarAsync<string>("SELECT to_jsonb(a)::text FROM platform.api_action_logs a WHERE user_id = @u", ("u", cashier.Id));
        row.Should().NotContain("123.45").And.NotContain("secret-in-query").And.NotContain(opened.Id.ToString());
    }

    [Fact] // US-10-06-AC2, TS-10-036. Requests without a valid session (401) are not logged either
    public async Task Reading_and_signing_in_are_not_logged()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await user.GetAsync("/api/v1/auth/me");
        await pharmacy.LoginAsync(user.Email);
        await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");
        await (user with { Token = "nonsense" }).PostAsync("/api/v1/auth/logout-all");
        await user.PutAsync("/api/v1/me/preferences", new { theme = "Dark" }); // written after the others

        (await AppearsAsync("method = 'PUT'", user.Id)).Should().BeTrue();
        (await CountAsync("true", user.Id)).Should().Be(1);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.api_action_logs WHERE route_template LIKE '%/login' OR method = 'GET'")).Should().Be(0);
    }

    [Fact] // US-10-06-AC3, TS-10-037
    public async Task Refused_and_failed_attempts_are_logged()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var url = $"/api/v1/branches/{pharmacy.BranchId}/inventory/adjustments";

        (await cashier.PostAsync(url, new { })).Status.Should().Be(403);
        (await cashier.PostAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/cash-sessions", new { })).Status.Should().Be(403);
        (await cashier.PostAsync($"/api/v1/branches/{Guid.NewGuid()}/cash-sessions", new { })).Status.Should().Be(404);
        (await cashier.PutAsync("/api/v1/me/preferences", new { theme = "Pink" })).Status.Should().Be(400);
        await pharmacy.DuringAsync("platform.user_preferences", Faults.Error, async () => (await cashier.PutAsync("/api/v1/me/preferences", new { theme = "Dark" })).Status.Should().Be(500));

        (await AppearsAsync("status_code = 500", cashier.Id)).Should().BeTrue("the status is the one that the user got");
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(status_code || ' ' || COALESCE(branch_id::text, '-'), ',' ORDER BY occurred_at, id) FROM platform.api_action_logs WHERE user_id = @u", ("u", cashier.Id)))
            .Should().Be($"403 {pharmacy.BranchId},403 {pharmacy.OtherBranchId},404 -,400 -,500 -");
    }

    [Fact] // US-10-06-AC4, TS-10-038 (CS-07)
    public async Task A_manager_sees_the_own_branches_newest_first_and_in_pages()
    {
        var (manager, user, start) = (await pharmacy.UserAsync(SystemRoles.Manager), Guid.CreateVersion7(), new DateTimeOffset(2026, 11, 3, 8, 0, 0, TimeSpan.Zero));
        for (var i = 0; i < 5; i++)
        {
            await InsertAsync(pharmacy.OrganizationId, pharmacy.BranchId, user, start.AddHours(i), $"/api/v1/own/{i}", i == 4 ? 403 : 200);
        }

        await InsertAsync(pharmacy.OrganizationId, pharmacy.OtherBranchId, user, start);
        await InsertAsync(pharmacy.OrganizationId, null, user, start);
        await InsertAsync(pharmacy.OrganizationId, pharmacy.BranchId, Guid.CreateVersion7(), start);
        var url = $"{Activity}?userId={user}&from=2026-11-01&to=2026-11-07";

        var first = await manager.GetAsync($"{url}&limit=2");
        first.Status.Should().Be(200, first.Text);
        var second = await manager.GetAsync($"{url}&limit=200&cursor={Uri.EscapeDataString(first["nextCursor"].GetString()!)}");

        first["items"].EnumerateArray().Concat(second["items"].EnumerateArray()).Select(i => i.GetProperty("route").GetString())
            .Should().Equal(Enumerable.Range(0, 5).Reverse().Select(i => $"/api/v1/own/{i}"));
        second["nextCursor"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await manager.GetAsync($"{url}&statusClass=4"))["items"].GetArrayLength().Should().Be(1);
        (await manager.GetAsync($"{url}&route=/api/v1/own/2"))["items"].GetArrayLength().Should().Be(1);
        (await manager.GetAsync($"{url}&branchId={pharmacy.OtherBranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await pharmacy.Owner.GetAsync(url))["items"].GetArrayLength().Should().Be(7);
    }

    [Fact] // US-10-06-AC5, TS-10-038 (CS-08)
    public async Task The_range_the_permission_and_the_organization_are_checked()
    {
        var foreign = Guid.CreateVersion7();
        await InsertAsync(Guid.CreateVersion7(), null, foreign, new DateTimeOffset(2026, 11, 3, 8, 0, 0, TimeSpan.Zero));

        async Task RefusedAsync(string query, int status, string code)
        {
            var refused = await pharmacy.Owner.GetAsync($"{Activity}?{query}");
            (refused.Status, refused.Code).Should().Be((status, code), query);
        }

        await RefusedAsync("from=2026-10-01&to=2026-11-14", 400, "AUDIT.INVALID_DATE_RANGE"); // 45 days
        await RefusedAsync("from=2026-10-01&to=2026-11-01", 400, "AUDIT.INVALID_DATE_RANGE"); // 32 days
        await RefusedAsync("from=2026-10-02", 400, "AUDIT.INVALID_DATE_RANGE");
        await RefusedAsync("from=2026-10-02&to=2026-11-01&limit=201", 400, "COMMON.VALIDATION_FAILED");
        await RefusedAsync("from=2026-10-02&to=2026-11-01&statusClass=3", 400, "COMMON.VALIDATION_FAILED");
        await RefusedAsync("from=2026-10-02&to=2026-11-01&method=GET", 400, "COMMON.VALIDATION_FAILED");
        (await (await pharmacy.UserAsync(SystemRoles.Cashier)).GetAsync($"{Activity}?from=2026-11-01&to=2026-11-07")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.Owner.GetAsync($"{Activity}?userId={foreign}&from=2026-10-15&to=2026-11-14"))["items"].GetArrayLength().Should().Be(0);
    }

    private Task<string> MonthsAsync() => pharmacy.ScalarAsync<string>("SELECT string_agg(c.relname, ',' ORDER BY c.relname) FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid WHERE i.inhparent = 'platform.api_action_logs'::regclass");

    [Fact] // US-10-06-AC6, TS-10-039
    public async Task Months_older_than_180_days_are_dropped_and_the_next_one_exists_in_advance()
    {
        var job = pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == "platform.action-log-maintenance");
        await InsertAsync(pharmacy.OrganizationId, null, pharmacy.OwnerId, new DateTimeOffset(2030, 1, 31, 23, 59, 59, TimeSpan.Zero));
        await InsertAsync(pharmacy.OrganizationId, null, pharmacy.OwnerId, new DateTimeOffset(2030, 2, 1, 0, 0, 0, TimeSpan.Zero));
        try
        {
            // 180 days after 31 January are over on 31 July, those after 28 February on 28 August.
            pharmacy.Factory.Clock.Now = new DateTimeOffset(2030, 7, 31, 12, 0, 0, TimeSpan.Zero);
            await job.RunAsync(default);
            await job.RunAsync(default); // twice changes nothing more
        }
        finally
        {
            pharmacy.Factory.Clock.Now = null;
        }

        var months = await MonthsAsync();
        months.Should().NotContain("2030_01").And.Contain("2030_02").And.Contain("2030_07").And.Contain("2030_08");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.api_action_logs WHERE occurred_at >= '2030-01-01'")).Should().Be(1);

        // The present months were older than 180 days then; the log goes on all the same.
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await user.PutAsync("/api/v1/me/preferences", new { theme = "Dark" });
        (await AppearsAsync("true", user.Id)).Should().BeTrue("the writer creates a missing month itself");
    }

    [Fact] // NFR-10-014, and the edge case of US-10-06: the log never delays or breaks a request
    public async Task A_full_buffer_or_a_database_that_refuses_costs_no_request()
    {
        var buffer = new ActionLogBuffer();
        var entry = new ActionLogEntry(Guid.CreateVersion7(), DateTimeOffset.UtcNow, Guid.NewGuid(), null, Guid.NewGuid(), "POST", "/x", 200, 1, "c", null, null);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 30_000; i++)
        {
            buffer.Add(entry);
        }

        (watch.Elapsed.TotalMilliseconds / 30_000).Should().BeLessThan(2, "of p95 2 ms");
        buffer.TakeDropped().Should().Be(10_000);
        buffer.Take(int.MaxValue).Should().HaveCount(20_000);

        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.DuringAsync("platform.api_action_logs", Faults.Error, async () => (await user.PutAsync("/api/v1/me/preferences", new { theme = "Dark" })).Status.Should().Be(200));
    }

    [Fact] // At most what the last seconds brought is lost, and nothing when the application stops in order
    public async Task Stopping_the_application_writes_what_is_left()
    {
        var (buffer, user) = (new ActionLogBuffer(), Guid.CreateVersion7());
        using var writer = new ActionLogWriter(buffer, pharmacy.Factory.Services, NullLogger<ActionLogWriter>.Instance);
        await writer.StartAsync(default);
        for (var i = 0; i < 2500; i++)
        {
            buffer.Add(new ActionLogEntry(Guid.CreateVersion7(), DateTimeOffset.UtcNow, pharmacy.OrganizationId, null, user, "POST", "/x", 200, 1, "c", null, "Browser"));
        }

        await writer.StopAsync(default);

        (await CountAsync("true", user)).Should().Be(2500);
    }
}
