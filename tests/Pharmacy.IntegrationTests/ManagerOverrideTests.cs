using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class ManagerOverrideTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Discount = "sales.discounts.override";
    private static readonly string Hash = new('a', 64);

    private string Url => $"/api/v1/branches/{pharmacy.BranchId}/auth/override";

    private Task<ApiResponse> RequestAsync(TestUser cashier, TestUser approver, string password = TestPharmacy.Password, string permission = Discount, string contextType = "DiscountAboveLimit")
        => cashier.PostAsync(Url, new { overriderEmail = approver.Email, password, permission, contextType, contextHash = Hash.ToUpperInvariant(), reason = "Loyal customer" });

    private OverrideUse Use(TestUser cashier, Guid id) => new(id, pharmacy.OrganizationId, pharmacy.BranchId, cashier.Id, Discount, OverrideContexts.DiscountAboveLimit, Hash, "Sale", Guid.CreateVersion7(), "test");

    /// <summary>Uses an override like a sale does: inside its own transaction.</summary>
    private async Task<ApprovedOverride?> ConsumeAsync(OverrideUse use, bool commit = true)
    {
        await using var connection = new NpgsqlConnection(pharmacy.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var approved = await pharmacy.Factory.Services.GetRequiredService<IManagerOverrides>().ConsumeAsync(tx, use, CancellationToken.None);
        if (commit) await tx.CommitAsync();
        return approved;
    }

    [Fact] // US-01-17-AC1, US-06-07-AC1, TS-01-080
    public async Task A_manager_approves_without_getting_a_session()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);

        var granted = await RequestAsync(cashier, manager);

        granted.Status.Should().Be(200);
        granted["overridingUser"].GetProperty("id").GetGuid().Should().Be(manager.Id);
        granted["overridingUser"].GetProperty("fullName").GetString().Should().Be("Test MANAGER");
        granted["expiresAt"].GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddSeconds(120), TimeSpan.FromSeconds(10));
        var id = granted["managerOverrideId"].GetGuid();
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = @u", ("u", manager.Id))).Should().Be(1, "only the one of the test itself");
        (await pharmacy.AuditCountAsync("IDENTITY.OVERRIDE_GRANTED", id)).Should().Be(1);

        var approved = await ConsumeAsync(Use(cashier, id));
        approved!.ApprovedByUserId.Should().Be(manager.Id);
        approved.ApproverRoles.Should().BeEquivalentTo(SystemRoles.Manager);
        approved.Reason.Should().Be("Loyal customer");
        (await pharmacy.AuditCountAsync("IDENTITY.OVERRIDE_CONSUMED", id)).Should().Be(1);
    }

    [Fact] // SPEC-06 §8.6
    public async Task The_lifetime_comes_from_the_settings()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await SetLifetimeAsync(601)).Should().Be(400);
        (await SetLifetimeAsync(600)).Should().Be(200);

        var id = (await RequestAsync(cashier, pharmacy.Owner))["managerOverrideId"].GetGuid();

        (await pharmacy.ScalarAsync<bool>("SELECT expires_at - issued_at = interval '600 seconds' FROM identity.manager_overrides WHERE id = @id", ("id", id))).Should().BeTrue();
        (await SetLifetimeAsync(120)).Should().Be(200);

        async Task<int> SetLifetimeAsync(int seconds)
        {
            var etag = (await pharmacy.Owner.GetAsync("/api/v1/settings/organization")).ETag;
            return (await pharmacy.Owner.PatchAsync("/api/v1/settings/organization", new { values = new Dictionary<string, int> { ["ManagerOverrideTtlSeconds"] = seconds } }, etag)).Status;
        }
    }

    [Fact] // US-01-17-AC2, TS-01-081, US-06-07-AC6
    public async Task An_override_is_used_once_and_only_for_what_was_approved()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var colleague = await pharmacy.UserAsync(SystemRoles.Cashier);
        var id = (await RequestAsync(cashier, pharmacy.Owner))["managerOverrideId"].GetGuid();
        var use = Use(cashier, id);

        foreach (var wrong in new[]
        {
            use with { ContextHash = new string('b', 64) }, use with { ContextType = OverrideContexts.SaleVoid }, use with { Permission = "sales.sales.void" },
            use with { BranchId = pharmacy.OtherBranchId }, use with { RequestedByUserId = colleague.Id }, use with { OrganizationId = Guid.NewGuid() }, use with { OverrideId = Guid.NewGuid() },
        })
        {
            (await ConsumeAsync(wrong)).Should().BeNull();
        }

        (await ConsumeAsync(use, commit: false)).Should().NotBeNull();
        (await ConsumeAsync(use)).Should().NotBeNull("the sale before was rolled back");
        (await ConsumeAsync(use)).Should().BeNull();

        var expired = (await RequestAsync(cashier, pharmacy.Owner))["managerOverrideId"].GetGuid();
        await pharmacy.ExecuteAsync("UPDATE identity.manager_overrides SET issued_at = now() - interval '121 seconds', expires_at = now() - interval '1 second' WHERE id = @id", ("id", expired));
        (await ConsumeAsync(Use(cashier, expired))).Should().BeNull();
    }

    [Fact] // TS-01-083
    public async Task Of_simultaneous_uses_exactly_one_succeeds()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        for (var round = 0; round < 5; round++)
        {
            var id = (await RequestAsync(cashier, pharmacy.Owner))["managerOverrideId"].GetGuid();

            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ConsumeAsync(Use(cashier, id)))));

            results.Count(r => r is not null).Should().Be(1);
        }
    }

    [Fact] // US-01-17-AC3, US-10-01-AC7 (refused approval), TS-01-082
    public async Task Every_refusal_looks_the_same_and_is_audited()
    {
        var approver = await pharmacy.UserAsync(SystemRoles.Manager);
        var elsewhere = await pharmacy.UserAsync(SystemRoles.Manager, false, pharmacy.OtherBranchId);
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var deactivated = await pharmacy.UserAsync(SystemRoles.Manager);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", deactivated.Id));
        var temporary = await pharmacy.UserAsync(SystemRoles.Manager);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET must_change_password = true WHERE id = @u", ("u", temporary.Id));
        var unknown = approver with { Email = "nobody@example.eg" };

        string? body = null;
        foreach (var (who, password) in new[] { (approver, "Wrong-Pass-123"), (elsewhere, TestPharmacy.Password), (pharmacist, TestPharmacy.Password), (deactivated, TestPharmacy.Password), (temporary, TestPharmacy.Password), (unknown, "x") })
        {
            var cashier = await pharmacy.UserAsync(SystemRoles.Cashier); // a new one, because of the limit per requester
            var refused = await RequestAsync(cashier, who, password);
            refused.Status.Should().Be(403);
            refused.Code.Should().Be("IDENTITY.OVERRIDE_DENIED");
            (body ??= refused["title"].GetString()).Should().Be(refused["title"].GetString());
            (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'IDENTITY.OVERRIDE_DENIED' AND actor_user_id = @u", ("u", cashier.Id))).Should().Be(1);
        }

        (await RequestAsync(approver, approver)).Code.Should().Be("IDENTITY.OVERRIDE_DENIED", "nobody approves their own request");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.manager_overrides WHERE approved_by_user_id = ANY (@ids)", ("ids", new[] { approver.Id, elsewhere.Id, pharmacist.Id }))).Should().Be(0);
    }

    [Fact] // US-06-07-AC7, US-01-17 authorization rules and VR-01-018, VR-01-019
    public async Task The_requester_needs_the_pos_permission_the_branch_and_valid_input()
    {
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        var elsewhere = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.OtherBranchId);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        (await RequestAsync(accountant, pharmacy.Owner)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await RequestAsync(elsewhere, pharmacy.Owner)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await RequestAsync(cashier, pharmacy.Owner, permission: "identity.users.create"))["errors"].GetProperty("permission")[0].GetString().Should().Be("IDENTITY.OVERRIDE_PERMISSION_NOT_ELIGIBLE");
        var empty = await cashier.PostAsync(Url, new { contextHash = "xyz", reason = new string('r', 201) });
        empty.Status.Should().Be(400);
        empty["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("overriderEmail", "password", "permission", "contextType", "contextHash", "reason");
    }

    [Fact] // US-01-17 edge case, FR-01-016, US-06-07-AC5
    public async Task Wrong_passwords_lock_the_approver_and_then_the_requester_is_slowed_down()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        for (var i = 0; i < 6; i++) (await RequestAsync(cashier, pharmacy.Owner)).Status.Should().Be(200, "granted overrides do not count");

        for (var i = 0; i < 5; i++) (await RequestAsync(cashier, manager, "Wrong-Pass-123")).Code.Should().Be("IDENTITY.OVERRIDE_DENIED");

        (await pharmacy.LoginAsync(manager.Email)).Status.Should().Be(423);
        (await manager.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);
        var limited = await RequestAsync(cashier, pharmacy.Owner);
        limited.Status.Should().Be(429);
        limited.Code.Should().Be("COMMON.RATE_LIMITED");
        (await RequestAsync(await pharmacy.UserAsync(SystemRoles.Cashier), manager)).Code.Should().Be("IDENTITY.OVERRIDE_DENIED", "a locked approver is refused without saying why");
    }

    [Theory] // BR-01-015: the approver is active, holds the permission and is in scope when the approval is used
    [InlineData("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u")]
    [InlineData("DELETE FROM identity.user_roles WHERE user_id = @u")]
    [InlineData("DELETE FROM identity.user_branches WHERE user_id = @u")]
    public async Task An_approval_ends_with_the_rights_of_the_approver(string change)
    {
        var (cashier, manager) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Manager));
        var id = (await RequestAsync(cashier, manager))["managerOverrideId"].GetGuid();

        await pharmacy.ExecuteAsync(change, ("u", manager.Id));

        (await ConsumeAsync(Use(cashier, id))).Should().BeNull();
    }
}
