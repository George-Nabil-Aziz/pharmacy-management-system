using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class TemporaryPasswordTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task<object> NewUserAsync(string role = SystemRoles.Inventory, string? email = null, Guid? branchId = null, bool allBranches = false) => new
    {
        email = email ?? $"new{Guid.NewGuid():N}@example.eg",
        fullName = "Sara Adel",
        phoneNumber = "01012345678",
        roleIds = new[] { await pharmacy.RoleIdAsync(role) },
        branches = allBranches ? [] : new[] { new { branchId = branchId ?? pharmacy.BranchId, isDefault = true } },
        allBranches,
    };

    [Fact] // US-01-12-AC1, AC2, TS-01-060, TS-01-061
    public async Task A_new_user_signs_in_with_the_temporary_password_and_must_change_it()
    {
        var email = $"sara{Guid.NewGuid():N}@example.eg";
        var created = await pharmacy.Owner.PostAsync("/api/v1/users", await NewUserAsync(email: email));

        created.Status.Should().Be(201);
        var temporary = created["temporaryPassword"].GetString()!;
        temporary.Should().HaveLength(12);
        PasswordPolicy.Check(temporary, email).Should().BeEmpty();
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(coalesce(before_json::text, '') || coalesce(after_json::text, ''), '') FROM platform.audit_logs WHERE action = 'IDENTITY.USER_CREATED' AND entity_id = @u", ("u", created.Id)))
            .Should().Contain("INVENTORY").And.NotContain(temporary);
        (await pharmacy.ScalarAsync<string>("SELECT phone_number FROM identity.users WHERE id = @u", ("u", created.Id))).Should().Be("+201012345678");

        var login = await pharmacy.LoginAsync(email, temporary);
        login["restriction"].GetString().Should().Be("PasswordChangeRequired");
        var user = new TestUser(pharmacy, created.Id, email, login["accessToken"].GetString()!);
        (await user.GetAsync($"/test/branches/{pharmacy.BranchId}")).Code.Should().Be("IDENTITY.PASSWORD_CHANGE_REQUIRED");
        (await user.PostAsync("/api/v1/auth/password/change", new { currentPassword = temporary, newPassword = "Delta-Clinic-77" })).Status.Should().Be(204);
        (await user.GetAsync($"/test/branches/{pharmacy.BranchId}")).Status.Should().Be(200);
    }

    [Fact] // US-01-12 error scenarios, US-01-11-AC6, VR-01-001...014
    public async Task Creation_checks_fields_duplicates_scope_and_escalation()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        async Task<ApiResponse> CreateAsync(TestUser actor, object body) => await actor.PostAsync("/api/v1/users", body);

        var invalid = await CreateAsync(pharmacy.Owner, new { email = "x", fullName = "1", phoneNumber = "12", preferredLanguage = "fr" });
        invalid.Status.Should().Be(400);
        invalid["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("email", "fullName", "phoneNumber", "preferredLanguage", "roleIds");

        var existing = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await CreateAsync(pharmacy.Owner, await NewUserAsync(email: existing.Email.ToUpperInvariant()))).Code.Should().Be("IDENTITY.EMAIL_ALREADY_EXISTS");

        (await CreateAsync(manager, await NewUserAsync(SystemRoles.Owner))).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await CreateAsync(manager, await NewUserAsync(SystemRoles.Pharmacist))).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION", "a pharmacist holds permissions a manager does not");
        (await CreateAsync(manager, await NewUserAsync(allBranches: true))).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await CreateAsync(manager, await NewUserAsync(branchId: pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await CreateAsync(manager, await NewUserAsync(branchId: Guid.NewGuid()))).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
        (await CreateAsync(manager, await NewUserAsync())).Status.Should().Be(201);

        var role = await pharmacy.RoleIdAsync(SystemRoles.Cashier);
        async Task<string?> BranchErrorAsync(params object[] branches)
            => (await CreateAsync(pharmacy.Owner, new { email = "b@example.eg", fullName = "Sara Adel", roleIds = new[] { role }, branches }))["errors"].GetProperty("branches")[0].GetString();
        (await BranchErrorAsync()).Should().Be("IDENTITY.BRANCH_ASSIGNMENT_REQUIRED");
        (await BranchErrorAsync(new { branchId = pharmacy.BranchId, isDefault = false })).Should().Be("IDENTITY.DEFAULT_BRANCH_INVALID");
        (await BranchErrorAsync(new { branchId = pharmacy.BranchId, isDefault = true }, new { branchId = pharmacy.BranchId, isDefault = false })).Should().Be("IDENTITY.BRANCH_INVALID");
        (await CreateAsync(pharmacy.Owner, new { email = "b@example.eg", fullName = "Sara Adel", roleIds = new[] { Guid.NewGuid() }, allBranches = true })).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
    }

    [Fact] // US-01-12-AC3, TS-01-062
    public async Task A_manager_resets_to_a_temporary_password_which_also_unlocks()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.SignInAsync(user.Id, user.Email);
        for (var i = 0; i < 5; i++) await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");

        var reset = await manager.PostAsync($"/api/v1/users/{user.Id}/password-reset", new { mode = "temporaryPassword" });

        reset.Status.Should().Be(200);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = @u AND revoke_reason = 'PasswordReset'", ("u", user.Id))).Should().Be(2);
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(401);
        (await pharmacy.LoginAsync(user.Email, reset["temporaryPassword"].GetString()!))["restriction"].GetString().Should().Be("PasswordChangeRequired");
        (await pharmacy.AuditCountAsync("IDENTITY.PASSWORD_RESET_COMPLETED", user.Id)).Should().Be(1);
    }

    [Fact] // US-01-12-AC4, TS-01-062
    public async Task An_owner_resets_by_email()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Manager);

        (await pharmacy.Owner.PostAsync($"/api/v1/users/{user.Id}/password-reset", new { mode = "email" })).Status.Should().Be(202);

        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(401);
        (await pharmacy.ScalarAsync<Guid>("SELECT issued_by_user_id FROM identity.user_tokens WHERE user_id = @u", ("u", user.Id))).Should().Be(pharmacy.OwnerId);
        (await pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token = await pharmacy.LastTokenAsync(user.Email), newPassword = "Delta-Clinic-77" })).Status.Should().Be(204);
    }

    [Fact] // US-01-12-AC5, AC6, TS-01-063
    public async Task Resets_outside_the_scope_of_the_actor_are_refused()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var orgWideManager = await pharmacy.UserAsync(SystemRoles.Manager, allBranches: true);
        var otherBranch = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.BranchId, pharmacy.OtherBranchId);
        async Task<ApiResponse> ResetAsync(TestUser actor, Guid id, string mode = "temporaryPassword") => await actor.PostAsync($"/api/v1/users/{id}/password-reset", new { mode });

        (await ResetAsync(otherBranch, manager.Id)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await ResetAsync(manager, pharmacy.OwnerId)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await ResetAsync(orgWideManager, pharmacy.OwnerId)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE", "it would let a manager take over the owner's account");
        (await ResetAsync(manager, orgWideManager.Id)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await ResetAsync(manager, otherBranch.Id)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await ResetAsync(pharmacy.Owner, pharmacy.OwnerId)).Code.Should().Be("IDENTITY.SELF_MODIFICATION_FORBIDDEN");
        (await ResetAsync(pharmacy.Owner, Guid.NewGuid())).Code.Should().Be("IDENTITY.USER_NOT_FOUND");
        (await ResetAsync(pharmacy.Owner, manager.Id, "sms")).Code.Should().Be("COMMON.VALIDATION_FAILED");

        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", otherBranch.Id));
        (await ResetAsync(pharmacy.Owner, otherBranch.Id)).Code.Should().Be("IDENTITY.INVALID_STATUS_TRANSITION");
        (await pharmacy.Owner.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);
    }
}
