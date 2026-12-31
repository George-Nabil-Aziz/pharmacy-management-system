using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;
using static Pharmacy.IntegrationTests.ReportData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-15: notifications by e-mail and as a daily digest. The e-mails are only queued here; EmailJobTests sends them to a server of its own.</summary>
public sealed class NotificationDeliveryTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Url = "/api/v1/notifications";
    private const string Preferences = "/api/v1/me/notification-preferences";
    private const string Settings = "/api/v1/settings/organization";

    private static readonly string[] Both = ["InApp", "Email"];
    private static readonly string[] InApp = ["InApp"];
    private static readonly string[] Keepers = ["INVENTORY"];
    private static readonly Dictionary<string, object?> LowStock = new() { ["medicineName"] = new { en = "Panadol 500mg", ar = "بنادول" }, ["sellableQty"] = 12, ["reorderMin"] = 20 };

    public async Task InitializeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        await pharmacy.ExecuteAsync("DELETE FROM platform.notification_rules; DELETE FROM platform.notification_recipients; DELETE FROM platform.notifications; DELETE FROM platform.emails");
        await pharmacy.SetAsync(Settings, "EmailNotificationsEnabled", true);
        await pharmacy.SetAsync(Settings, "DigestLocalTime", "08:00");
    }

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private Task DeliverAsync(string? mailServer = "mail.invalid")
        => ActivatorUtilities.CreateInstance<NotificationDeliveryJob>(pharmacy.Factory.Services, new EmailOptions { SmtpHost = mailServer }).RunAsync(CancellationToken.None);

    private async Task RuleAsync(string type, string mode, string[] channels, Guid? branch = null)
    {
        var url = branch is null ? "/api/v1/notification-rules" : $"/api/v1/branches/{branch}/notification-rules";
        var saved = await pharmacy.Owner.PutAsync($"{url}/{type}", new { enabled = true, recipientRoles = Keepers, deliveryMode = mode, channels });
        saved.Status.Should().Be(200, saved.Text);
    }

    private Task<Result> TellAsync(string type = "LOW_STOCK", Guid? branch = null) => pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
    {
        await pharmacy.Factory.Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(
            new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, branch ?? pharmacy.BranchId, type, type == "LOW_STOCK" ? LowStock : new Dictionary<string, object?> { ["valuation"] = 1234.50m }, "Medicine", Guid.NewGuid()));
        return Result.Success();
    });

    /// <summary>A keeper of the stock whose address is confirmed, unless told otherwise.</summary>
    private async Task<TestUser> KeeperAsync(bool confirmed = true, params Guid[] branches)
    {
        var user = await pharmacy.UserAsync(SystemRoles.Inventory, branches: branches);
        if (confirmed) await pharmacy.ExecuteAsync("UPDATE identity.users SET email_confirmed_at = now(), preferred_language = 'en' WHERE id = @u", ("u", user.Id));
        return user;
    }

    private Task<long> EmailsAsync(TestUser user) => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.emails WHERE recipient = @r", ("r", user.Email));

    private static async Task<List<JsonElement>> ListAsync(TestUser user, string query = "") => (await user.GetAsync(Url + "?limit=100" + query)).Items();

    private static object OptOuts(params string[] types) => new { emailOptOuts = types };

    private static async Task<long> UnreadAsync(TestUser user) => (await user.GetAsync(Url + "/unread-count"))["total"].GetInt64();

    [Fact] // US-10-15-AC1, TS-10-078, FR-10-034, BR-10-009
    public async Task An_email_goes_to_confirmed_addresses_without_an_opt_out_and_says_no_values()
    {
        var (keeper, unconfirmed, refuses, reads) = (await KeeperAsync(), await KeeperAsync(confirmed: false), await KeeperAsync(), await KeeperAsync());
        var mine = await refuses.GetAsync(Preferences);
        mine["items"].EnumerateArray().Select(i => i.GetProperty("type").GetString()).Should().Contain("LOW_STOCK").And.NotContain(["CASH_VARIANCE_ABOVE_THRESHOLD", "DIGEST"]);
        (await refuses.PutAsync(Preferences, OptOuts("LOW_STOCK"), mine.ETag)).Status.Should().Be(200);
        await RuleAsync("LOW_STOCK", "Immediate", Both);

        await TellAsync();
        await TellAsync("NEAR_EXPIRY"); // its rule has no e-mail
        await reads.PostAsync(Url + "/read-all");
        await DeliverAsync();
        await Task.WhenAll(DeliverAsync(), DeliverAsync());

        (await EmailsAsync(keeper)).Should().Be(1);
        (await EmailsAsync(unconfirmed)).Should().Be(0);
        (await EmailsAsync(refuses)).Should().Be(0);
        (await EmailsAsync(reads)).Should().Be(0, "it was read already");
        var body = await pharmacy.LastEmailAsync(keeper.Email);
        body.Should().Contain("Low stock").And.Contain("/notifications").And.NotContain("Panadol").And.NotContain("12").And.NotContain("20");
        (await pharmacy.ScalarAsync<int[]>("SELECT retry_minutes FROM platform.emails WHERE recipient = @r", ("r", keeper.Email))).Should().Equal(1, 5, 30);
        (await ListAsync(refuses)).Should().HaveCount(2, "in the program everybody has them");
    }

    [Fact] // US-10-15-AC1, FR-10-034: off by default, and nothing is kept for the day it is turned on
    public async Task Without_the_setting_or_a_mail_server_nothing_is_sent_later_either()
    {
        var keeper = await KeeperAsync();
        await RuleAsync("LOW_STOCK", "Immediate", Both);
        await TellAsync();
        await DeliverAsync(mailServer: null);
        await DeliverAsync();
        (await EmailsAsync(keeper)).Should().Be(0);

        await pharmacy.SetAsync(Settings, "EmailNotificationsEnabled", false);
        await TellAsync();
        await DeliverAsync();
        await pharmacy.SetAsync(Settings, "EmailNotificationsEnabled", true);
        await DeliverAsync();
        (await EmailsAsync(keeper)).Should().Be(0);
        (await keeper.GetAsync("/api/v1/settings/definitions")).Body.EnumerateArray().Single(d => d.GetProperty("key").GetString() == "EmailNotificationsEnabled").GetProperty("default").GetBoolean().Should().BeFalse();
    }

    [Fact] // US-10-15-AC1, FR-10-035, TS-10-078
    public async Task A_digest_collects_what_came_until_its_time_and_there_is_none_without_items()
    {
        var keeper = await KeeperAsync();
        await RuleAsync("LOW_STOCK", "DailyDigest", Both);
        await RuleAsync("NEAR_EXPIRY", "DailyDigest", InApp);
        pharmacy.SetClock("2027-01-10T08:00:00"); // 10:00 in Cairo, after the digest of 08:00
        await TellAsync();
        await TellAsync();
        await TellAsync("NEAR_EXPIRY");
        await TellAsync("EXPIRED_DETECTED"); // without a rule: at once
        (await ListAsync(keeper)).Select(i => i.GetProperty("type").GetString()).Should().Equal("EXPIRED_DETECTED");
        (await UnreadAsync(keeper)).Should().Be(1);
        await DeliverAsync();
        pharmacy.SetClock("2027-01-11T05:59:00"); // 07:59
        await DeliverAsync();
        (await ListAsync(keeper)).Should().HaveCount(1, "it is not yet time");

        pharmacy.SetClock("2027-01-11T06:00:00");
        await Task.WhenAll(DeliverAsync(), DeliverAsync(), DeliverAsync());

        var digest = (await ListAsync(keeper))[0];
        digest.GetProperty("type").GetString().Should().Be("DIGEST");
        digest.GetProperty("parameters").GetProperty("itemCount").GetInt32().Should().Be(3);
        digest.GetProperty("parameters").GetProperty("types").EnumerateArray().Select(t => (t.GetProperty("type").GetString(), t.GetProperty("count").GetInt32())).Should().Equal(("LOW_STOCK", 2), ("NEAR_EXPIRY", 1));
        (await ListAsync(keeper)).Should().HaveCount(2);
        (await UnreadAsync(keeper)).Should().Be(2, "the digest counts as one");
        (await ListAsync(keeper, $"&digest={digest.GetProperty("entity").GetProperty("id").GetGuid()}")).Should().HaveCount(3);
        (await EmailsAsync(keeper)).Should().Be(1);
        (await pharmacy.LastEmailAsync(keeper.Email)).Should().Contain("- Low stock: 2").And.NotContain("Medicines near", "its rule has no e-mail").And.NotContain("Panadol");

        await TellAsync(); // after the digest of today
        await DeliverAsync();
        (await ListAsync(keeper)).Should().HaveCount(2);
        pharmacy.SetClock("2027-01-12T06:00:00");
        await DeliverAsync();
        (await ListAsync(keeper)).Should().HaveCount(3);
        pharmacy.SetClock("2027-01-13T06:00:00");
        await DeliverAsync();
        (await ListAsync(keeper)).Should().HaveCount(3, "nothing came, so there is no digest");
    }

    [Fact] // US-10-15-AC1, FR-10-035, BR-10-017, R-6: the time of the branch, and only what the user may still see
    public async Task The_digest_follows_the_branch_and_the_rights_of_the_day()
    {
        var (one, both) = (await KeeperAsync(), await KeeperAsync(true, pharmacy.BranchId, pharmacy.OtherBranchId));
        await pharmacy.SetAsync($"/api/v1/branches/{pharmacy.BranchId}/settings", "DigestLocalTime", "06:15");
        await RuleAsync("LOW_STOCK", "DailyDigest", InApp);
        pharmacy.SetClock("2027-02-10T12:00:00");
        await TellAsync();
        await TellAsync(branch: pharmacy.OtherBranchId);

        pharmacy.SetClock("2027-02-11T04:15:00"); // 06:15
        await DeliverAsync();
        (await ListAsync(one)).Should().ContainSingle();
        (await ListAsync(both)).Should().BeEmpty("two branches: the time of the organization, 08:00");
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_branches WHERE user_id = @u AND branch_id = @b", ("u", both.Id), ("b", pharmacy.OtherBranchId));
        pharmacy.SetClock("2027-02-11T06:00:00");
        await DeliverAsync();
        (await ListAsync(both)).Single().GetProperty("parameters").GetProperty("itemCount").GetInt32().Should().Be(1);
        (await pharmacy.Owner.DeleteAsync($"/api/v1/branches/{pharmacy.BranchId}/settings/DigestLocalTime")).Status.Should().Be(204);
    }

    [Theory] // US-10-15-AC1, FR-10-035: one digest for each local date, also when the clocks change (Cairo: end of 28 October and 30 April 2027)
    [InlineData("23:15", "2027-10-28T20:14:00", "2027-10-28T20:15:00", "2027-10-28T21:20:00", "2027-10-29T21:15:00")] // 23:15 comes twice: the first one counts
    [InlineData("00:15", "2027-04-29T22:14:00", "2027-04-29T22:15:00", "2027-04-29T22:50:00", "2027-04-30T21:15:00")] // 00:15 does not exist: 01:15 instead
    public async Task There_is_one_digest_a_day_when_the_clocks_change(string time, string before, string due, string later, string nextDay)
    {
        await pharmacy.SetAsync(Settings, "DigestLocalTime", time);
        var keeper = await KeeperAsync();
        await RuleAsync("LOW_STOCK", "DailyDigest", InApp);
        async Task<int> DigestsAt(string now, bool tell = false)
        {
            pharmacy.SetClock(now);
            await DeliverAsync();
            if (tell) await TellAsync();
            return (await ListAsync(keeper)).Count;
        }

        pharmacy.SetClock("2027-04-20T10:00:00");
        await DeliverAsync();
        pharmacy.SetClock(before);
        await TellAsync();
        (await DigestsAt(before)).Should().Be(0);
        (await DigestsAt(due, tell: true)).Should().Be(1);
        (await DigestsAt(later, tell: true)).Should().Be(1);
        (await DigestsAt(later)).Should().Be(1);
        (await DigestsAt(nextDay)).Should().Be(2);
        (await ListAsync(keeper))[0].GetProperty("parameters").GetProperty("itemCount").GetInt32().Should().Be(2, "nothing is lost");
    }

    [Fact] // US-10-15-AC1, FR-10-035
    public async Task A_later_time_makes_no_second_digest_on_the_same_day()
    {
        var keeper = await KeeperAsync();
        await RuleAsync("LOW_STOCK", "DailyDigest", InApp);
        pharmacy.SetClock("2027-03-10T05:00:00");
        await TellAsync();
        pharmacy.SetClock("2027-03-10T06:00:00"); // 08:00
        await DeliverAsync();
        await TellAsync();
        await pharmacy.SetAsync(Settings, "DigestLocalTime", "10:00");
        foreach (var (now, digests) in new[] { ("2027-03-10T07:30:00", 1), ("2027-03-10T08:00:00", 1), ("2027-03-11T07:59:00", 1), ("2027-03-11T08:00:00", 2) })
        {
            pharmacy.SetClock(now);
            await DeliverAsync();
            (await ListAsync(keeper)).Should().HaveCount(digests, now);
        }
    }

    [Fact] // US-10-15-AC2, TS-10-079, VR-10-019
    public async Task Wrong_choices_are_refused_and_change_nothing()
    {
        var keeper = await KeeperAsync();
        var before = await keeper.GetAsync(Preferences);
        (await keeper.PutAsync(Preferences, OptOuts("LOW_STOCK"))).Status.Should().Be(428);
        (await keeper.PutAsync(Preferences, OptOuts("LOW_STOCK"), "\"x\"")).Status.Should().Be(412);
        (await keeper.PutAsync(Preferences, OptOuts("LOW_STOCK", "NOPE"), before.ETag)).Code.Should().Be("NOTIFICATIONS.UNKNOWN_TYPE");
        (await keeper.PutAsync(Preferences, OptOuts("DIGEST"), before.ETag)).Code.Should().Be("NOTIFICATIONS.UNKNOWN_TYPE");
        (await keeper.PutAsync(Preferences, new { }, before.ETag)).FieldError("emailOptOuts").Should().Be("COMMON.REQUIRED");
        (await keeper.GetAsync(Preferences)).Text.Should().Be(before.Text);
        var parallel = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => keeper.PutAsync(Preferences, OptOuts("LOW_STOCK"), before.ETag)));
        parallel.Select(p => p.Status).Order().Should().Equal(200, 412, 412, 412, 412);
        foreach (var (key, value) in new (string, object)[] { ("DigestLocalTime", "08:10"), ("DigestLocalTime", "24:00"), ("EmailNotificationsEnabled", "yes") })
        {
            var refused = await pharmacy.Owner.PatchAsync(Settings, new { values = new Dictionary<string, object> { [key] = value } }, (await pharmacy.Owner.GetAsync(Settings)).ETag);
            refused.FieldError(key).Should().Be("SETTINGS.INVALID_VALUE");
        }
    }

    [Fact] // US-10-15-AC3, TS-10-080
    public async Task Rules_need_their_permission_and_everybody_changes_only_the_own_choices()
    {
        var (keeper, other) = (await KeeperAsync(), await KeeperAsync());
        var body = new { enabled = true, recipientRoles = Keepers, deliveryMode = "DailyDigest", channels = Both };
        (await keeper.PutAsync("/api/v1/notification-rules/LOW_STOCK", body)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await (await pharmacy.UserAsync(SystemRoles.Manager)).PutAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/notification-rules/LOW_STOCK", body)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await keeper.PutAsync(Preferences, OptOuts("LOW_STOCK"), (await keeper.GetAsync(Preferences)).ETag)).Status.Should().Be(200);
        (await other.GetAsync(Preferences))["items"].EnumerateArray().Should().OnlyContain(i => !i.GetProperty("emailOptOut").GetBoolean());
    }

    [Fact] // US-10-15-AC1, FR-10-034: the link confirms the address once
    public async Task An_address_is_confirmed_with_a_link()
    {
        var keeper = await KeeperAsync(confirmed: false);
        (await keeper.GetAsync(Preferences))["emailConfirmed"].GetBoolean().Should().BeFalse();
        (await keeper.PostAsync("/api/v1/me/email-confirmation")).Status.Should().Be(202);
        var token = await pharmacy.LastTokenAsync(keeper.Email);

        (await pharmacy.AnonymousAsync("/api/v1/auth/email/confirm", new { token = "wrong" })).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED");
        (await pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token, newPassword = "Another-Pass-2027" })).Code.Should().Be("IDENTITY.TOKEN_INVALID_OR_EXPIRED", "it is no link for a password");
        (await pharmacy.AnonymousAsync("/api/v1/auth/email/confirm", new { token })).Status.Should().Be(204);

        (await keeper.GetAsync(Preferences))["emailConfirmed"].GetBoolean().Should().BeTrue();
        (await pharmacy.AnonymousAsync("/api/v1/auth/email/confirm", new { token })).Status.Should().Be(400);
        (await keeper.PostAsync("/api/v1/me/email-confirmation")).Status.Should().Be(202);
        (await EmailsAsync(keeper)).Should().Be(1, "it is confirmed already");
        await keeper.PostAsync("/api/v1/me/email-confirmation");
        (await keeper.PostAsync("/api/v1/me/email-confirmation")).Status.Should().Be(429);
    }

    [Fact] // US-10-15-AC1: a used link for a password proves the address too
    public async Task A_password_reset_by_email_confirms_the_address()
    {
        var keeper = await KeeperAsync(confirmed: false);
        await pharmacy.AnonymousAsync("/api/v1/auth/password/forgot", new { email = keeper.Email });
        (await pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token = await pharmacy.LastTokenAsync(keeper.Email), newPassword = "Another-Pass-2027" })).Status.Should().Be(204);

        (await pharmacy.ScalarAsync<bool>("SELECT email_confirmed_at IS NOT NULL FROM identity.users WHERE id = @u", ("u", keeper.Id))).Should().BeTrue();
    }
}
