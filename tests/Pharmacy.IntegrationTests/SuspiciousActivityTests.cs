using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Audit;
using static Pharmacy.IntegrationTests.ReportData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-07: the daily evaluation of voids, discounts and sign-ins. Each test has a month of its own.</summary>
public sealed class SuspiciousActivityTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Url = "/api/v1/audit/reports/suspicious-activity";

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private async Task<List<Guid>> AuditAsync(string action, int count, string at, Guid actor, object after, Guid? branch = null)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7()).ToList();
        foreach (var id in ids)
        {
            await pharmacy.ExecuteAsync("""
                INSERT INTO platform.audit_logs (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, after_json, correlation_id, occurred_at) VALUES (@id, @o, @b, @u, @a, 'Sale', gen_random_uuid(), @after::jsonb, 'c', @at::timestamptz)
                """, ("id", id), ("o", pharmacy.OrganizationId), ("b", branch ?? pharmacy.BranchId), ("u", actor), ("a", action), ("after", JsonSerializer.Serialize(after)), ("at", at));
        }

        return ids;
    }

    private Task<List<Guid>> VoidsAsync(TestUser cashier, int count, string at, Guid? branch = null) => AuditAsync("SALES.SALE_VOIDED", count, at, pharmacy.OwnerId, new { cashierId = cashier.Id }, branch);

    private async Task SignInAsync(TestUser user, string outcome, params string[] times)
    {
        foreach (var at in times)
        {
            await pharmacy.ExecuteAsync("INSERT INTO identity.login_attempts (id, user_id, email_hash, outcome, occurred_at) VALUES (gen_random_uuid(), @u, repeat('0', 64), @r, @at::timestamptz)", ("u", user.Id), ("r", outcome), ("at", at));
        }
    }

    private Task EvaluateAsync(string date) => pharmacy.Factory.Services.GetRequiredService<SuspiciousActivityEvaluator>().EvaluateAsync(pharmacy.OrganizationId, Date(date), CancellationToken.None);

    private async Task<List<JsonElement>> FindingsAsync(string date, TestUser? of = null)
    {
        var report = await pharmacy.Owner.GetAsync($"{Url}?date={date}");
        report.Status.Should().Be(200, report.Text);
        return [.. report.Items().Where(i => of is null || i.GetProperty("userId").GetGuid() == of.Id)];
    }

    private static string Rule(JsonElement finding) => finding.GetProperty("rule").GetString()!;

    private Task<long> ToldAsync(string date, Guid user)
        => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id WHERE n.type = 'SUSPICIOUS_ACTIVITY_DETECTED' AND n.event_key = @d AND r.user_id = @u", ("d", date), ("u", user));

    [Fact] // US-10-07-AC1, US-10-07-AC2, US-10-07-AC4, TS-10-040, TS-10-042
    public async Task More_voids_than_the_threshold_are_found_once_and_told_once()
    {
        var (c, d, manager) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager));
        var secondOwner = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        var entries = await VoidsAsync(c, 4, "2026-11-08T10:00:00Z");
        await VoidsAsync(d, 3, "2026-11-08T10:00:00Z");
        await VoidsAsync(d, 1, "2026-11-08T22:00:00Z"); // midnight in Cairo: the next date
        await VoidsAsync(d, 1, "2026-11-08T10:00:00Z", pharmacy.OtherBranchId); // each branch alone

        await EvaluateAsync("2026-11-08");

        var found = (await FindingsAsync("2026-11-08")).Single();
        (Rule(found), found.GetProperty("userId").GetGuid(), found.GetProperty("branchId").GetGuid(), found.GetProperty("count").GetInt32(), found.GetProperty("threshold").GetInt32()).Should().Be(("ExcessiveVoids", c.Id, pharmacy.BranchId, 4, 3));
        found.GetProperty("auditLogIds").EnumerateArray().Select(i => i.GetGuid()).Should().BeEquivalentTo(entries);
        (await pharmacy.Owner.GetAsync($"/api/v1/audit/logs/{entries[0]}")).Status.Should().Be(200);

        await Task.WhenAll(EvaluateAsync("2026-11-08"), EvaluateAsync("2026-11-08"), EvaluateAsync("2026-11-08"));
        (await FindingsAsync("2026-11-08")).Single().GetRawText().Should().Be(found.GetRawText());
        foreach (var (user, count) in new[] { (pharmacy.OwnerId, 1), (secondOwner.Id, 1), (manager.Id, 0) })
        {
            (await ToldAsync("2026-11-08", user)).Should().Be(count);
        }

        await VoidsAsync(d, 1, "2026-11-08T11:00:00Z"); // an entry that came late
        await EvaluateAsync("2026-11-08");
        (await FindingsAsync("2026-11-08")).Should().HaveCount(2);
        (await ToldAsync("2026-11-08", pharmacy.OwnerId)).Should().Be(1, "once for each date");
        await EvaluateAsync("2026-11-07");
        (await ToldAsync("2026-11-07", pharmacy.OwnerId)).Should().Be(0, "nothing was found");
    }

    [Fact] // US-10-07-AC1, FR-10-017: both the one who asks and the one who approves
    public async Task Discounts_count_for_the_cashier_and_for_the_approver()
    {
        var (cashier, other, approver) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager));
        Task DiscountsAsync(TestUser by, int count) => AuditAsync("SALES.DISCOUNT_OVERRIDE_APPROVED", count, "2026-06-10T10:00:00Z", by.Id, new { requestedBy = by.Id, approvedBy = approver.Id });
        await DiscountsAsync(cashier, 5);
        await DiscountsAsync(other, 1);

        await EvaluateAsync("2026-06-10");
        var found = (await FindingsAsync("2026-06-10")).Single();
        (Rule(found), found.GetProperty("userId").GetGuid(), found.GetProperty("count").GetInt32()).Should().Be(("ExcessiveDiscountApprovals", approver.Id, 6));

        await DiscountsAsync(cashier, 1);
        await EvaluateAsync("2026-06-10");
        (await FindingsAsync("2026-06-10")).Select(f => (Rule(f), f.GetProperty("userId").GetGuid(), f.GetProperty("count").GetInt32())).Should().BeEquivalentTo([("ExcessiveDiscountApprovals", approver.Id, 7), ("ExcessiveDiscountRequests", cashier.Id, 6)]);
    }

    [Fact] // US-10-07-AC3, TS-10-041
    public async Task A_sign_in_at_night_and_five_wrong_passwords_are_found()
    {
        var (night, morning, e, slow) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier));
        await SignInAsync(night, "Succeeded", "2026-01-15T21:40:00Z", "2026-01-15T04:59:59Z"); // 23:40 and 06:59:59 of the same date
        await SignInAsync(morning, "Succeeded", "2026-01-15T05:00:00Z", "2026-01-15T20:59:59Z", "2026-01-15T22:10:00Z"); // 07:00, 22:59:59, and 00:10 of the next date
        await SignInAsync(e, "Failed", "2026-01-15T10:00:00Z", "2026-01-15T10:03:00Z", "2026-01-15T10:06:00Z", "2026-01-15T10:09:00Z");
        await SignInAsync(e, "Locked", "2026-01-15T10:12:00Z");
        await SignInAsync(slow, "Failed", "2026-01-15T10:00:00Z", "2026-01-15T10:03:00Z", "2026-01-15T10:06:00Z", "2026-01-15T10:09:00Z", "2026-01-15T10:15:01Z");
        await SignInAsync(slow, "MfaRequired", "2026-01-15T10:10:00Z");

        await EvaluateAsync("2026-01-15");

        (await FindingsAsync("2026-01-15")).Select(f => (Rule(f), f.GetProperty("userId").GetGuid(), f.GetProperty("count").GetInt32())).Should().BeEquivalentTo([("AfterHoursLogin", night.Id, 2), ("FailedLoginBurst", e.Id, 5)]);
        var burst = (await FindingsAsync("2026-01-15", e)).Single();
        burst.GetProperty("times").EnumerateArray().Select(t => t.GetDateTimeOffset()).Should().HaveCount(5).And.BeInAscendingOrder();
        burst.GetProperty("auditLogIds").GetArrayLength().Should().Be(0, "sign-ins are not in the audit log");
        await EvaluateAsync("2026-01-16");
        (await FindingsAsync("2026-01-16", morning)).Should().ContainSingle();
    }

    [Fact] // US-10-07-AC3: the hours of the branch, and those of the organization for somebody with several branches
    public async Task The_hours_come_from_the_branch_of_the_user()
    {
        var branchSettings = $"/api/v1/branches/{pharmacy.BranchId}/settings";
        await pharmacy.SetAsync(branchSettings, "AuditAfterHoursStart", "01:00");
        var (own, both) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier, branches: [pharmacy.BranchId, pharmacy.OtherBranchId]));
        await SignInAsync(own, "Succeeded", "2026-02-10T21:30:00Z", "2026-02-09T23:30:00Z"); // 23:30, and 01:30
        await SignInAsync(both, "Succeeded", "2026-02-10T21:30:00Z");

        await EvaluateAsync("2026-02-10");

        (await FindingsAsync("2026-02-10", own)).Single().GetProperty("count").GetInt32().Should().Be(1);
        (await FindingsAsync("2026-02-10", both)).Single().GetProperty("branchId").ValueKind.Should().Be(JsonValueKind.Null);
        (await pharmacy.Owner.DeleteAsync($"{branchSettings}/AuditAfterHoursStart")).Status.Should().Be(204);
        (await RefusedAsync(branchSettings, "AuditAfterHoursEnd", "23:00")).Should().Be("SETTINGS.TIMES_EQUAL");
        (await RefusedAsync(branchSettings, "AuditAfterHoursEnd", "7:00")).Should().Be("SETTINGS.INVALID_VALUE");
        (await RefusedAsync("/api/v1/settings/organization", "SuspiciousVoidsPerCashierPerDay", 0)).Should().Be("SETTINGS.INVALID_VALUE");

        async Task<string?> RefusedAsync(string url, string key, object value)
            => (await pharmacy.Owner.PatchAsync(url, new { values = new Dictionary<string, object> { [key] = value } }, (await pharmacy.Owner.GetAsync(url)).ETag)).FieldError(key);
    }

    [Theory] // US-10-07-AC3: Egypt moves its clocks at midnight, on 24 April and at the end of 29 October 2026
    [InlineData("2026-10-29", "2026-10-29T20:30:00Z", true)] // 23:30, before the clocks go back
    [InlineData("2026-10-29", "2026-10-29T21:30:00Z", true)] // 23:30 again
    [InlineData("2026-10-30", "2026-10-29T21:59:59Z", false)]
    [InlineData("2026-10-30", "2026-10-29T22:00:00Z", true)]
    [InlineData("2026-04-23", "2026-04-23T21:59:59Z", true)]
    [InlineData("2026-04-24", "2026-04-23T22:00:00Z", true)] // 01:00: the hour after midnight does not exist
    [InlineData("2026-04-24", "2026-04-24T03:59:59Z", true)] // 06:59:59 in summer time
    [InlineData("2026-04-24", "2026-04-24T04:00:00Z", false)]
    public void A_change_of_the_clocks_moves_no_sign_in_to_another_day(string date, string at, bool found)
    {
        var act = new UserAct(Guid.NewGuid(), new FindingSource(Guid.NewGuid(), DateTimeOffset.Parse(at, CultureInfo.InvariantCulture)));

        SuspiciousActivity.SignInsAfterHours(Date(date), TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"), new AfterHours(new(23, 0), new(7, 0)), [act]).Any().Should().Be(found);
    }

    [Fact] // US-10-07-AC3: a burst across midnight belongs to the date of its fifth failure
    public void A_burst_across_midnight_is_found_on_the_date_of_the_fifth_failure()
    {
        var (user, cairo) = (Guid.NewGuid(), TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"));
        UserAct[] Failures(params int[] minutes) => [.. minutes.Select(m => new UserAct(user, new FindingSource(Guid.NewGuid(), new DateTimeOffset(2026, 1, 15, 22, 0, 0, TimeSpan.Zero).AddMinutes(m))))]; // from midnight
        var across = Failures(-10, -8, -6, -4, 5);

        SuspiciousActivity.FailedSignIns(new(2026, 1, 15), cairo, across).Should().BeEmpty();
        SuspiciousActivity.FailedSignIns(new(2026, 1, 16), cairo, across).Single().Sources.Should().HaveCount(5);
        SuspiciousActivity.FailedSignIns(new(2026, 1, 16), cairo, Failures(-10, -8, -6, -4, 6)).Should().BeEmpty("16 minutes are too long");
        SuspiciousActivity.FailedSignIns(new(2026, 1, 16), cairo, Failures(1, 2, 3, 4, 5, 6, 200)).Single().Sources.Should().HaveCount(6);
        new AfterHours(new(1, 0), new(5, 0)).Contains(new(5, 0)).Should().BeFalse();
    }

    [Fact] // US-10-07-AC5, TS-10-043
    public async Task Only_who_may_read_the_report_sees_it_and_only_a_month_at_once()
    {
        var other = await pharmacy.UserAsync(SystemRoles.Cashier);
        await VoidsAsync(other, 4, "2026-03-05T10:00:00Z", pharmacy.OtherBranchId);
        await EvaluateAsync("2026-03-05");
        (await FindingsAsync("2026-03-05")).Should().ContainSingle();
        (await (await pharmacy.UserAsync(SystemRoles.Manager)).GetAsync(Url + "?date=2026-03-05")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var auditor = await pharmacy.CustomUserAsync("audit.reports.read");
        (await auditor.GetAsync(Url + "?date=2026-03-05")).Items().Should().BeEmpty("it is another branch");
        (await pharmacy.Owner.GetAsync(Url + "?from=2026-03-01&to=2026-03-31")).Items().Should().ContainSingle();
        foreach (var query in new[] { "", "?from=2026-03-01&to=2026-04-01", "?from=2026-03-02&to=2026-03-01", "?from=2026-03-01", "?date=2026-03-01&to=2026-03-01" })
        {
            var refused = await pharmacy.Owner.GetAsync(Url + query);
            (refused.Status, refused.Code).Should().Be((400, "AUDIT.INVALID_DATE_RANGE"), query);
        }
    }

    [Fact] // US-10-07-AC4: a date is evaluated an hour after it ended, and missed nights are made up for
    public async Task The_job_evaluates_every_finished_date_once()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        await VoidsAsync(cashier, 4, "2027-03-02T10:00:00Z");
        await pharmacy.ExecuteAsync("INSERT INTO platform.suspicious_activity_runs (id, organization_id, business_date, evaluated_at) VALUES (gen_random_uuid(), @o, '2027-03-01', now())", ("o", pharmacy.OrganizationId));
        var job = pharmacy.Factory.Services.GetServices<IBackgroundJob>().OfType<SuspiciousActivityJob>().Single();
        Task<DateOnly> LastAsync() => pharmacy.ScalarAsync<DateOnly>("SELECT max(business_date) FROM platform.suspicious_activity_runs");

        pharmacy.SetClock("2027-03-02T22:59:00"); // 00:59
        await job.RunAsync(CancellationToken.None);
        (await LastAsync()).Should().Be(Date("2027-03-01"));
        pharmacy.SetClock("2027-03-04T23:00:00"); // 01:00
        await job.RunAsync(CancellationToken.None);
        await job.RunAsync(CancellationToken.None);

        (await LastAsync()).Should().Be(Date("2027-03-04"));
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.suspicious_activity_runs WHERE business_date > '2027-03-01'")).Should().Be(3);
        (await pharmacy.Owner.GetAsync(Url + "?date=2027-03-02")).Items().Should().ContainSingle();
        (await ToldAsync("2027-03-02", pharmacy.OwnerId)).Should().Be(1);
    }

    [Fact] // US-10-07-AC1: a real void names the cashier who sold, also when a manager voids
    public async Task A_void_counts_for_the_cashier_of_the_sale()
    {
        var (cashier, manager) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager));
        var medicine = await pharmacy.InStockAsync(100);
        var drawer = await CashDrawer.OpenAsync(cashier, 100);
        for (var i = 0; i < 4; i++)
        {
            var sale = await drawer.SoldAsync(10, SaleData.Line(medicine));
            (await manager.VoidAsync(sale.Id)).Status.Should().Be(200);
        }

        var today = await pharmacy.ScalarAsync<string>("SELECT to_char(now() AT TIME ZONE 'Africa/Cairo', 'YYYY-MM-DD')");
        await EvaluateAsync(today);
        (await FindingsAsync(today, cashier)).Single(f => Rule(f) == "ExcessiveVoids").GetProperty("count").GetInt32().Should().Be(4);
    }
}
