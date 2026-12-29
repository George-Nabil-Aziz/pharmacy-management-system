using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-11: rules about who receives which notification, for the organization and for one branch.</summary>
public sealed class NotificationRuleTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Url = "/api/v1/notification-rules";

    private static readonly string[] Managers = ["MANAGER"];
    private static readonly string[] Channels = ["InApp", "Email"];
    private static readonly string[] Unknown = ["InApp", "Sms"];
    private static readonly string[] EmailOnly = ["Email"];
    private static readonly string[] Owners = ["OWNER"];

    private string BranchUrl { get; } = $"/api/v1/branches/{pharmacy.BranchId}/notification-rules";

    public Task InitializeAsync() => pharmacy.ExecuteAsync("DELETE FROM platform.notification_rules"); // every test starts from the defaults

    public Task DisposeAsync() => Task.CompletedTask;

    private static object Rule(bool enabled, string[] roles, params Guid[] users) => new { enabled, recipientRoles = roles, recipientUserIds = users };

    private static async Task<JsonElement> RuleAsync(TestUser user, string url, string type) => (await user.GetAsync(url))["items"].EnumerateArray().Single(r => r.GetProperty("type").GetString() == type);

    private static string[] Texts(JsonElement rule, string property) => [.. rule.GetProperty(property).EnumerateArray().Select(e => e.GetString()!)];

    /// <summary>Publishes one event and says who of these users received it.</summary>
    private async Task<bool[]> ToldAsync(string type, Guid? branch, TestUser[] users, Guid? recipient = null, string? permission = null, Guid? except = null)
    {
        var entity = Guid.NewGuid();
        await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await pharmacy.Factory.Services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, branch, type,
                new Dictionary<string, object?>(), "Test", entity, RecipientUserId: recipient, Permission: permission, ExceptUserIds: except is { } one ? [one] : null));
            return Result.Success();
        });
        var told = new bool[users.Length];
        for (var i = 0; i < users.Length; i++)
        {
            told[i] = await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id WHERE n.entity_id = @e AND r.user_id = @u", ("e", entity), ("u", users[i].Id)) == 1;
        }

        return told;
    }

    [Fact] // US-10-11-AC1, TS-10-062, FR-10-028, BR-10-013
    public async Task A_branch_rule_goes_before_that_of_the_organization_and_that_before_the_default()
    {
        var both = new[] { pharmacy.BranchId, pharmacy.OtherBranchId };
        var (manager, keeper, pharmacist, second) = (await pharmacy.UserAsync(SystemRoles.Manager, branches: both), await pharmacy.UserAsync(SystemRoles.Inventory, branches: both),
            await pharmacy.UserAsync(SystemRoles.Pharmacist, branches: both), await pharmacy.UserAsync(SystemRoles.Pharmacist, branches: both));
        TestUser[] people = [manager, keeper, pharmacist, second];
        Task<bool[]> Main() => ToldAsync("LOW_STOCK", pharmacy.BranchId, people);
        Task<bool[]> Other() => ToldAsync("LOW_STOCK", pharmacy.OtherBranchId, people);

        var standard = await RuleAsync(pharmacy.Owner, Url, "LOW_STOCK");
        (standard.GetProperty("source").GetString(), standard.GetProperty("enabled").GetBoolean(), standard.GetProperty("etag").ValueKind).Should().Be(("Default", true, JsonValueKind.Null));
        Texts(standard, "recipientRoles").Should().BeEquivalentTo("MANAGER", "INVENTORY");
        (await Main()).Should().Equal(true, true, false, false);

        // The organization: only managers and one pharmacist by name.
        var organization = await pharmacy.Owner.PutAsync($"{Url}/LOW_STOCK", Rule(true, ["MANAGER"], pharmacist.Id));
        organization.Status.Should().Be(200, organization.Text);
        (await Main()).Should().Equal(true, false, true, false);
        (await Other()).Should().Equal(true, false, true, false);

        // One branch: the keepers.
        (await RuleAsync(manager, BranchUrl, "LOW_STOCK")).GetProperty("source").GetString().Should().Be("Organization");
        var branch = await manager.PutAsync($"{BranchUrl}/LOW_STOCK", Rule(true, ["INVENTORY"]));
        (branch.Status, branch["source"].GetString()).Should().Be((200, "Branch"), branch.Text);
        branch.ETag.Should().Be(branch["etag"].GetString());
        (await Main()).Should().Equal(false, true, false, false);
        (await Other()).Should().Equal([true, false, true, false], "the other branch follows the organization");

        // Off, for this branch only.
        var off = await manager.PutAsync($"{BranchUrl}/LOW_STOCK", Rule(false, []), branch.ETag);
        off.Status.Should().Be(200, off.Text);
        (await Main()).Should().OnlyContain(told => !told);
        (await Other()).Should().Equal(true, false, true, false);

        (await manager.DeleteAsync($"{BranchUrl}/LOW_STOCK")).Status.Should().Be(204);
        (await manager.DeleteAsync($"{BranchUrl}/LOW_STOCK")).Status.Should().Be(204, "repeating it changes nothing");
        (await Main()).Should().Equal(true, false, true, false);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'NOTIFICATIONS.RULE_CHANGED' AND branch_id = @b AND actor_user_id = @u", ("b", pharmacy.BranchId), ("u", manager.Id))).Should().Be(3);
        (await pharmacy.ScalarAsync<string>("SELECT after_json->'LOW_STOCK'->>'source' FROM platform.audit_logs WHERE action = 'NOTIFICATIONS.RULE_CHANGED' AND branch_id IS NULL AND actor_user_id = @u ORDER BY occurred_at DESC LIMIT 1", ("u", pharmacy.OwnerId))).Should().Be("Organization");
    }

    [Fact] // US-10-11-AC1, BR-10-008: a rule chooses, it never gives access
    public async Task Whoever_lost_the_permission_or_the_branch_receives_nothing_whatever_the_rule_says()
    {
        var (manager, named) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Manager));
        (await pharmacy.Owner.PutAsync($"{Url}/CASH_VARIANCE_ABOVE_THRESHOLD", Rule(true, ["MANAGER"], named.Id))).Status.Should().Be(200);
        (await ToldAsync("CASH_VARIANCE_ABOVE_THRESHOLD", pharmacy.BranchId, [manager, named])).Should().Equal(true, true);
        (await ToldAsync("CASH_VARIANCE_ABOVE_THRESHOLD", pharmacy.OtherBranchId, [manager, named])).Should().Equal(false, false);

        await pharmacy.ExecuteAsync("UPDATE identity.user_roles SET role_id = (SELECT id FROM identity.roles WHERE organization_id = @o AND system_code = 'CASHIER') WHERE user_id = @u", ("o", pharmacy.OrganizationId), ("u", named.Id));
        (await ToldAsync("CASH_VARIANCE_ABOVE_THRESHOLD", pharmacy.BranchId, [manager, named])).Should().Equal([true, false], "a cashier may not see the differences of others");
        (await RuleAsync(pharmacy.Owner, Url, "CASH_VARIANCE_ABOVE_THRESHOLD")).GetProperty("recipientUserIds").GetArrayLength().Should().Be(0, "somebody who cannot receive it is not shown as a recipient");

        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", manager.Id));
        (await ToldAsync("CASH_VARIANCE_ABOVE_THRESHOLD", pharmacy.BranchId, [manager])).Should().Equal(false);
    }

    [Fact] // US-10-11-AC1, FR-10-019: nobody wanted silence
    public async Task A_rule_whose_recipients_are_all_gone_falls_back_to_the_default()
    {
        var (manager, named) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Accountant));
        (await pharmacy.Owner.PutAsync($"{Url}/PO_RECEIVED", Rule(true, [], named.Id))).Status.Should().Be(200);
        (await ToldAsync("PO_RECEIVED", pharmacy.BranchId, [manager, named])).Should().Equal(false, true);
        (await ToldAsync("PO_RECEIVED", pharmacy.BranchId, [manager, named], except: named.Id)).Should().Equal([false, false], "it is an exclusion of the event, and the rule still has a recipient");

        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", named.Id));
        (await ToldAsync("PO_RECEIVED", pharmacy.BranchId, [manager, named])).Should().Equal(true, false);
    }

    [Fact] // US-10-11-AC1, US-01-09: a type about several kinds of documents, and custom roles
    public async Task Custom_roles_can_be_chosen_and_are_chosen_by_default_when_they_have_the_permission()
    {
        await pharmacy.UserAsync(SystemRoles.Manager); // the rule below has a recipient, so the default does not come back
        var approver = await pharmacy.CustomUserAsync("notifications.read", "inventory.write-offs.approve");
        var role = (await pharmacy.ScalarAsync<Guid>("SELECT role_id FROM identity.user_roles WHERE user_id = @u", ("u", approver.Id))).ToString();
        Task<bool[]> Told(string permission) => ToldAsync("ADJUSTMENT_PENDING_APPROVAL", pharmacy.BranchId, [approver], permission: permission);

        Texts(await RuleAsync(pharmacy.Owner, Url, "ADJUSTMENT_PENDING_APPROVAL"), "recipientRoles").Should().BeEquivalentTo("OWNER", "MANAGER", role);
        (await Told("inventory.write-offs.approve")).Should().Equal(true);

        var saved = await pharmacy.Owner.PutAsync($"{Url}/ADJUSTMENT_PENDING_APPROVAL", Rule(true, ["MANAGER"]));
        (await Told("inventory.write-offs.approve")).Should().Equal(false);
        (await pharmacy.Owner.PutAsync($"{Url}/ADJUSTMENT_PENDING_APPROVAL", Rule(true, ["MANAGER", role]), saved.ETag)).Status.Should().Be(200);
        (await Told("inventory.write-offs.approve")).Should().Equal(true);
        (await Told("inventory.stocktakes.approve")).Should().Equal([false], "it may not approve a stocktake");
    }

    [Fact] // US-10-11-AC1, BR-10-012, VR-10-014
    public async Task Mandatory_types_always_reach_the_owners()
    {
        const string type = "RECONCILIATION_DRIFT_DETECTED";
        foreach (var url in new[] { $"{Url}/{type}", $"{BranchUrl}/{type}", $"{Url}/AUDIT_CHAIN_INTEGRITY_FAILURE" })
        {
            foreach (var body in new[] { Rule(false, ["OWNER"]), Rule(true, [], pharmacy.OwnerId) }) // the owners, not one of them
            {
                var refused = await pharmacy.Owner.PutAsync(url, body);
                (refused.Status, refused.Code).Should().Be((422, "NOTIFICATIONS.MANDATORY_TYPE"), refused.Text);
            }
        }

        // Even a row that somebody wrote into the table by hand cannot silence them.
        await pharmacy.ExecuteAsync("""
            INSERT INTO platform.notification_rules (id, organization_id, branch_id, type, enabled, recipient_roles, recipient_user_ids, updated_at, updated_by)
            VALUES (gen_random_uuid(), @o, @b, 'RECONCILIATION_DRIFT_DETECTED', true, '{}', '{}', now(), @u), (gen_random_uuid(), @o, NULL, 'AUDIT_CHAIN_INTEGRITY_FAILURE', false, '{}', '{}', now(), @u)
            """, ("o", pharmacy.OrganizationId), ("b", pharmacy.BranchId), ("u", pharmacy.OwnerId));
        (await ToldAsync(type, pharmacy.BranchId, [pharmacy.Owner])).Should().Equal(true);
        (await ToldAsync("AUDIT_CHAIN_INTEGRITY_FAILURE", null, [pharmacy.Owner])).Should().Equal(true);
    }

    [Fact] // US-10-11-AC1: a personal type can be switched off, but has no other recipients
    public async Task A_notification_to_one_person_can_only_be_switched_off()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await RuleAsync(pharmacy.Owner, BranchUrl, "RETURN_REJECTED")).GetProperty("personal").GetBoolean().Should().BeTrue();
        (await pharmacy.Owner.PutAsync($"{BranchUrl}/RETURN_REJECTED", Rule(true, ["CASHIER"]))).Code.Should().Be("NOTIFICATIONS.INVALID_RECIPIENT");
        (await ToldAsync("RETURN_REJECTED", pharmacy.BranchId, [cashier, pharmacy.Owner], cashier.Id)).Should().Equal(true, false);

        (await pharmacy.Owner.PutAsync($"{BranchUrl}/RETURN_REJECTED", Rule(false, []))).Status.Should().Be(200);
        (await ToldAsync("RETURN_REJECTED", pharmacy.BranchId, [cashier], cashier.Id)).Should().Equal(false);
    }

    [Fact] // US-10-11-AC1, FR-10-028: the delivery is part of the rule, and a branch may choose another one
    public async Task A_rule_says_how_it_is_delivered()
    {
        var saved = await pharmacy.Owner.PutAsync($"{Url}/LOW_STOCK", new { enabled = true, recipientRoles = Managers, deliveryMode = "DailyDigest", channels = Channels });

        saved.Status.Should().Be(200, saved.Text);
        (saved["deliveryMode"].GetString(), Texts(saved.Body, "channels").Length).Should().Be(("DailyDigest", 2));
        Texts(await RuleAsync(pharmacy.Owner, BranchUrl, "LOW_STOCK"), "channels").Should().Equal("InApp", "Email");
        var branch = await pharmacy.Owner.PutAsync($"{BranchUrl}/LOW_STOCK", Rule(true, ["MANAGER"]));
        (branch["deliveryMode"].GetString(), Texts(branch.Body, "channels").Single()).Should().Be(("Immediate", "InApp"));
    }

    [Fact] // US-10-11-AC2, TS-10-063, VR-10-012 to VR-10-015
    public async Task Wrong_rules_are_refused_and_change_nothing()
    {
        var (cashier, elsewhere) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager, branches: pharmacy.OtherBranchId));
        async Task Refused(string url, object body, int status, string code, string? field = null)
        {
            var answer = await pharmacy.Owner.PutAsync(url, body);
            (answer.Status, answer.Code).Should().Be((status, code), answer.Text);
            if (field is not null) answer["errors"].EnumerateObject().Select(e => e.Name).Should().Contain(field);
        }

        await Refused($"{Url}/NOPE", Rule(true, ["OWNER"]), 400, "NOTIFICATIONS.UNKNOWN_TYPE");
        await Refused($"{BranchUrl}/EXPORT_READY", Rule(false, []), 400, "NOTIFICATIONS.UNKNOWN_TYPE"); // belongs to no branch
        await Refused($"{Url}/LOW_STOCK", new { }, 400, "COMMON.VALIDATION_FAILED", "enabled");
        await Refused($"{Url}/LOW_STOCK", Rule(true, []), 400, "COMMON.VALIDATION_FAILED", "recipientRoles");
        await Refused($"{Url}/LOW_STOCK", new { enabled = true, recipientRoles = Managers, deliveryMode = "Weekly" }, 400, "COMMON.VALIDATION_FAILED", "deliveryMode");
        await Refused($"{Url}/LOW_STOCK", new { enabled = true, recipientRoles = Managers, channels = Unknown }, 400, "COMMON.VALIDATION_FAILED", "channels");
        await Refused($"{Url}/LOW_STOCK", new { enabled = true, recipientRoles = Managers, channels = EmailOnly }, 400, "COMMON.VALIDATION_FAILED", "channels"); // the program always shows it
        await Refused($"{Url}/BACKGROUND_JOB_FAILING", new { enabled = true, recipientRoles = Owners, deliveryMode = "DailyDigest" }, 400, "COMMON.VALIDATION_FAILED", "deliveryMode"); // mandatory: always at once
        await Refused($"{Url}/DIGEST", Rule(false, []), 400, "NOTIFICATIONS.UNKNOWN_TYPE"); // it follows the types inside it
        await Refused($"{Url}/LOW_STOCK", Rule(true, ["NIGHTWATCH"]), 422, "NOTIFICATIONS.INVALID_RECIPIENT", "recipientRoles");
        await Refused($"{Url}/CASH_VARIANCE_ABOVE_THRESHOLD", Rule(true, ["CASHIER"]), 422, "NOTIFICATIONS.INVALID_RECIPIENT", "recipientRoles");
        await Refused($"{Url}/CASH_VARIANCE_ABOVE_THRESHOLD", Rule(true, ["OWNER"], cashier.Id), 422, "NOTIFICATIONS.INVALID_RECIPIENT", "recipientUserIds");
        await Refused($"{BranchUrl}/CASH_VARIANCE_ABOVE_THRESHOLD", Rule(true, [], elsewhere.Id), 422, "NOTIFICATIONS.INVALID_RECIPIENT", "recipientUserIds");
        await Refused($"{Url}/LOW_STOCK", Rule(true, ["OWNER"], Guid.NewGuid()), 422, "NOTIFICATIONS.INVALID_RECIPIENT", "recipientUserIds");

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_rules")).Should().Be(0);
    }

    [Fact] // US-10-11-AC2, FR-10-028: optimistic concurrency
    public async Task Two_people_do_not_overwrite_each_other()
    {
        var parallel = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => pharmacy.Owner.PutAsync($"{Url}/NEAR_EXPIRY", Rule(true, ["MANAGER"]))));
        parallel.Count(a => a.Status == 200).Should().Be(1);
        parallel.Where(a => a.Status != 200).Should().OnlyContain(a => a.Status == 412 || a.Status == 428);
        var etag = parallel.Single(a => a.Status == 200).ETag;

        (await pharmacy.Owner.PutAsync($"{Url}/NEAR_EXPIRY", Rule(true, ["OWNER"]))).Code.Should().Be("COMMON.PRECONDITION_REQUIRED");
        (await pharmacy.Owner.PutAsync($"{Url}/NEAR_EXPIRY", Rule(true, ["OWNER"]), "\"1\"")).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await pharmacy.Owner.PutAsync($"{BranchUrl}/NEAR_EXPIRY", Rule(true, ["OWNER"]), etag)).Status.Should().Be(412, "the branch has no rule yet; the version is that of the organization");
        (await pharmacy.Owner.PutAsync($"{Url}/NEAR_EXPIRY", Rule(true, ["OWNER"]), etag)).Status.Should().Be(200);
    }

    [Fact] // US-10-11-AC3, TS-10-064, SPEC-10 §11: a manager changes the rules of their branches only
    public async Task The_rules_need_the_permission_and_the_right_scope()
    {
        var (manager, keeper) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Inventory));
        var otherBranch = $"/api/v1/branches/{pharmacy.OtherBranchId}/notification-rules";

        (await keeper.GetAsync(BranchUrl)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await keeper.PutAsync($"{BranchUrl}/LOW_STOCK", Rule(false, []))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.GetAsync(otherBranch)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.DeleteAsync($"{otherBranch}/LOW_STOCK")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.GetAsync(Url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.PutAsync($"{Url}/LOW_STOCK", Rule(false, []))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_rules")).Should().Be(0);

        var offered = (await manager.GetAsync(BranchUrl))["users"].EnumerateArray().Select(u => u.GetProperty("id").GetGuid()).ToList();
        offered.Should().Contain([manager.Id, keeper.Id, pharmacy.OwnerId]);
        offered.Should().NotContain((await pharmacy.UserAsync(SystemRoles.Manager, branches: pharmacy.OtherBranchId)).Id);
    }

    [Fact] // SPEC-10 §10
    public async Task The_types_have_names()
    {
        var types = (await (await pharmacy.UserAsync(SystemRoles.Cashier)).GetAsync("/api/v1/notification-types")).Body.EnumerateArray().ToList();

        types.Select(t => t.GetProperty("type").GetString()).Should().BeEquivalentTo(NotificationRoutes.All.Keys);
        types.Single(t => t.GetProperty("type").GetString() == "LOW_STOCK").GetProperty("name").GetString().Should().Be("مخزون منخفض");
    }
}
