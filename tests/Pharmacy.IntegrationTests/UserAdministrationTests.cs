using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class UserAdministrationTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static string Url(TestUser user, string action = "") => $"/api/v1/users/{user.Id}{(action.Length == 0 ? "" : "/" + action)}";

    private async Task<string> ETagAsync(TestUser user) => (await pharmacy.Owner.GetAsync(Url(user))).ETag!;

    private async Task<ApiResponse> SetRolesAsync(TestUser actor, TestUser user, params string[] roles)
        => await actor.PutAsync(Url(user, "roles"), new { roleIds = await Task.WhenAll(roles.Select(pharmacy.RoleIdAsync)) }, await ETagAsync(user));

    private async Task<ApiResponse> SetBranchesAsync(TestUser actor, TestUser user, params Guid[] branches)
        => await actor.PutAsync(Url(user, "branches"), new { branches = branches.Select((b, i) => new { branchId = b, isDefault = i == 0 }) }, await ETagAsync(user));

    private async Task<ApiResponse> SetScopeAsync(TestUser actor, TestUser user, bool allBranches)
        => await actor.PutAsync(Url(user, "scope"), new { allBranches }, await ETagAsync(user));

    [Fact] // US-01-13-AC1, TS-01-064
    public async Task The_directory_is_filtered_paged_and_limited_to_shared_branches()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var elsewhere = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.OtherBranchId);
        var both = await pharmacy.UserAsync(SystemRoles.Inventory, false, pharmacy.OtherBranchId, pharmacy.BranchId);
        async Task<List<Guid>> IdsAsync(TestUser actor, string query)
        {
            var response = await actor.GetAsync($"/api/v1/users?pageSize=100&{query}");
            response.Status.Should().Be(200);
            return [.. response["items"].EnumerateArray().Select(u => u.GetProperty("id").GetGuid())];
        }

        (await IdsAsync(manager, "")).Should().Contain([manager.Id, cashier.Id, both.Id]).And.NotContain([elsewhere.Id, pharmacy.OwnerId]);
        (await IdsAsync(pharmacy.Owner, "")).Should().Contain([manager.Id, cashier.Id, both.Id, elsewhere.Id, pharmacy.OwnerId]);

        (await IdsAsync(pharmacy.Owner, $"roleId={await pharmacy.RoleIdAsync(SystemRoles.Cashier)}")).Should().Contain([cashier.Id, elsewhere.Id]).And.NotContain(manager.Id);
        (await IdsAsync(pharmacy.Owner, $"branchId={pharmacy.OtherBranchId}")).Should().Contain([both.Id, elsewhere.Id]).And.NotContain(cashier.Id);
        (await IdsAsync(manager, $"branchId={pharmacy.OtherBranchId}")).Should().Contain(both.Id).And.NotContain(elsewhere.Id);
        (await IdsAsync(pharmacy.Owner, $"search={cashier.Email[..30].ToUpperInvariant()}")).Should().BeEquivalentTo([cashier.Id]);
        (await IdsAsync(pharmacy.Owner, "search=omar")).Should().BeEquivalentTo([pharmacy.OwnerId]);
        (await IdsAsync(pharmacy.Owner, "search=%25%25")).Should().BeEmpty("% is not a wildcard");

        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Locked', locked_until = now() + interval '5 minutes' WHERE id = @u", ("u", cashier.Id));
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Locked', locked_until = now() - interval '5 minutes' WHERE id = @u", ("u", both.Id));
        (await IdsAsync(pharmacy.Owner, "status=Locked")).Should().BeEquivalentTo([cashier.Id]);

        var page = await pharmacy.Owner.GetAsync("/api/v1/users?page=2&pageSize=1");
        page["items"].GetArrayLength().Should().Be(1);
        page["totalCount"].GetInt32().Should().BeGreaterThan(4);
        (await pharmacy.Owner.GetAsync("/api/v1/users?search=x")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await pharmacy.Owner.GetAsync("/api/v1/users?status=Nope")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await cashier.GetAsync("/api/v1/users")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // US-01-13-AC2, TS-01-065
    public async Task A_profile_is_updated_only_with_the_current_etag()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var detail = await manager.GetAsync(Url(user));
        detail["roles"][0].GetProperty("systemCode").GetString().Should().Be("CASHIER");
        detail["branches"][0].GetProperty("branchId").GetGuid().Should().Be(pharmacy.BranchId);

        var updated = await manager.PatchAsync(Url(user), new { fullName = " سارة عادل ", phoneNumber = "01112345678" }, detail.ETag);
        updated.Status.Should().Be(200);
        updated["fullName"].GetString().Should().Be("سارة عادل");
        updated["phoneNumber"].GetString().Should().Be("+201112345678");
        updated.ETag.Should().NotBe(detail.ETag);

        (await manager.PatchAsync(Url(user), new { fullName = "Sara Adel" }, detail.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await manager.PatchAsync(Url(user), new { fullName = "Sara Adel" })).Code.Should().Be("COMMON.PRECONDITION_REQUIRED");
        (await manager.PatchAsync(Url(user), new { fullName = "1", phoneNumber = "1" }, updated.ETag))["errors"].EnumerateObject().Should().HaveCount(2);

        var cleared = await manager.PatchAsync(Url(user), new { phoneNumber = "" }, updated.ETag);
        cleared["fullName"].GetString().Should().Be("سارة عادل");
        cleared["phoneNumber"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await pharmacy.AuditCountAsync("IDENTITY.USER_UPDATED", user.Id)).Should().Be(2);
    }

    [Fact] // US-01-13-AC2: only a change of the user is a conflict, not a sign-in
    public async Task A_sign_in_of_the_edited_user_is_no_conflict()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var etag = await ETagAsync(user);

        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(200);

        (await ETagAsync(user)).Should().Be(etag);
        var renamed = await pharmacy.Owner.PatchAsync(Url(user), new { fullName = "Sara Adel" }, etag);
        renamed.Status.Should().Be(200);

        // Every change of an administrator still is one, in both directions.
        var roles = await SetRolesAsync(pharmacy.Owner, user, SystemRoles.Inventory);
        roles.Status.Should().Be(200);
        (await pharmacy.Owner.PatchAsync(Url(user), new { fullName = "Sara" }, renamed.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        var branches = await SetBranchesAsync(pharmacy.Owner, user, pharmacy.OtherBranchId);
        branches.Status.Should().Be(200);
        (await pharmacy.Owner.PatchAsync(Url(user), new { fullName = "Sara" }, roles.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await SetScopeAsync(pharmacy.Owner, user, true)).Status.Should().Be(200);
        (await pharmacy.Owner.PatchAsync(Url(user), new { fullName = "Sara" }, branches.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        etag = await ETagAsync(user);
        (await pharmacy.Owner.PostAsync(Url(user, "deactivate"), new { reason = "Left the pharmacy" })).Status.Should().Be(204);
        (await pharmacy.Owner.PatchAsync(Url(user), new { fullName = "Sara" }, etag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
    }

    [Fact] // US-01-13-AC3, TS-01-066
    public async Task Users_outside_the_scope_cannot_be_read_or_changed()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        var elsewhere = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.OtherBranchId);
        var both = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.BranchId, pharmacy.OtherBranchId);

        (await accountant.PatchAsync(Url(both), new { fullName = "Hacked" }, "\"1\"")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.GetAsync(Url(elsewhere))).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.GetAsync(Url(both))).Status.Should().Be(200, "one shared branch is enough to see a user");
        (await manager.PatchAsync(Url(both), new { fullName = "Hacked" }, await ETagAsync(both))).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE", "managing needs all of the user's branches");
        (await pharmacy.Owner.GetAsync($"/api/v1/users/{Guid.NewGuid()}")).Code.Should().Be("IDENTITY.USER_NOT_FOUND");
        (await pharmacy.Owner.GetAsync(Url(both)))["fullName"].GetString().Should().Be("Test CASHIER");
    }

    [Fact] // US-01-14-AC1, TS-01-068
    public async Task Replaced_roles_apply_to_the_next_request()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await user.GetAsync("/api/v1/users")).Status.Should().Be(403);

        var changed = await SetRolesAsync(pharmacy.Owner, user, SystemRoles.Manager, SystemRoles.Pharmacist);

        changed.Status.Should().Be(200);
        changed.ETag.Should().Be(await ETagAsync(user));
        (await user.GetAsync("/api/v1/users")).Status.Should().Be(200);
        (await user.GetAsync("/api/v1/auth/me"))["roles"].EnumerateArray().Select(r => r.GetString()).Should().BeEquivalentTo("MANAGER", "PHARMACIST");
        (await pharmacy.ScalarAsync<string>("SELECT (before_json->'roles')::text || (after_json->'roles')::text FROM platform.audit_logs WHERE action = 'IDENTITY.USER_ROLES_CHANGED' AND entity_id = @u", ("u", user.Id)))
            .Should().Be("""["CASHIER"]["MANAGER", "PHARMACIST"]""");

        (await pharmacy.Owner.PutAsync(Url(user, "roles"), new { roleIds = Array.Empty<Guid>() }, changed.ETag)).Code.Should().Be("COMMON.VALIDATION_FAILED");
        (await pharmacy.Owner.PutAsync(Url(user, "roles"), new { roleIds = new[] { Guid.NewGuid() } }, changed.ETag)).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
        (await pharmacy.Owner.PutAsync(Url(user, "roles"), new { roleIds = new[] { await pharmacy.RoleIdAsync("CASHIER") } })).Status.Should().Be(428);
        (await pharmacy.Owner.PutAsync(Url(user, "roles"), new { roleIds = new[] { await pharmacy.RoleIdAsync("CASHIER") } }, "\"1\"")).Status.Should().Be(412);
    }

    [Fact] // US-01-14-AC2, US-02-09-AC1, AC2, AC3, AC5, AC6, TS-01-069, TS-02-047, TS-02-048, TS-02-049, TS-02-051
    public async Task Branches_and_scope_apply_to_the_next_request()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var other = $"/test/branches/{pharmacy.OtherBranchId}";
        (await user.GetAsync(other)).Status.Should().Be(403);

        (await SetBranchesAsync(pharmacy.Owner, user, pharmacy.OtherBranchId, pharmacy.BranchId)).Status.Should().Be(200);
        (await user.GetAsync(other)).Status.Should().Be(200);
        var mine = (await user.GetAsync("/api/v1/me/branches")).Body.EnumerateArray().ToList();
        mine.Select(b => (b.GetProperty("code").GetString(), b.GetProperty("isDefault").GetBoolean())).Should().BeEquivalentTo([("ALX02", true), ("CAI01", false)]);
        mine[0].GetProperty("timeZone").GetString().Should().Be("Africa/Cairo");

        await pharmacy.ExecuteAsync("UPDATE org.branches SET status = 'Inactive' WHERE id = @b", ("b", pharmacy.OtherBranchId));
        (await user.GetAsync("/api/v1/me/branches")).Body.GetArrayLength().Should().Be(1, "inactive branches are left out");
        (await SetBranchesAsync(pharmacy.Owner, user, pharmacy.OtherBranchId))["errors"].GetProperty("branches")[0].GetString().Should().Be("IDENTITY.BRANCH_INVALID");
        await pharmacy.ExecuteAsync("UPDATE org.branches SET status = 'Active' WHERE id = @b", ("b", pharmacy.OtherBranchId));

        (await SetBranchesAsync(pharmacy.Owner, user, pharmacy.BranchId)).Status.Should().Be(200);
        (await user.GetAsync(other)).Status.Should().Be(403);
        (await SetBranchesAsync(pharmacy.Owner, user))["errors"].GetProperty("branches")[0].GetString().Should().Be("IDENTITY.BRANCH_ASSIGNMENT_REQUIRED");

        (await SetScopeAsync(pharmacy.Owner, user, true))["allBranches"].GetBoolean().Should().BeTrue();
        (await user.GetAsync(other)).Status.Should().Be(200);
        (await SetScopeAsync(pharmacy.Owner, user, false)).Status.Should().Be(200);
        (await user.GetAsync(other)).Status.Should().Be(403);
        (await pharmacy.AuditCountAsync("ORG.BRANCH_ASSIGNMENT_CHANGED", user.Id)).Should().Be(4);

        var unassigned = await pharmacy.UserAsync(SystemRoles.Accountant, allBranches: true);
        (await SetScopeAsync(pharmacy.Owner, unassigned, false))["errors"].GetProperty("branches")[0].GetString().Should().Be("IDENTITY.BRANCH_ASSIGNMENT_REQUIRED");
        var secondOwner = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        (await SetScopeAsync(pharmacy.Owner, secondOwner, false)).Code.Should().Be("ORG.OWNER_SCOPE_FIXED");
        await SetRolesAsync(pharmacy.Owner, secondOwner, SystemRoles.Cashier);
        (await SetRolesAsync(pharmacy.Owner, user, SystemRoles.Owner))["allBranches"].GetBoolean().Should().BeTrue("an owner always has all branches");
        await SetRolesAsync(pharmacy.Owner, user, SystemRoles.Cashier);
    }

    [Fact] // US-01-14-AC3, US-02-09-AC4, AC7, TS-01-070, TS-02-050, TS-02-052
    public async Task Self_change_escalation_and_out_of_scope_targets_are_refused()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var both = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.BranchId, pharmacy.OtherBranchId);

        (await SetRolesAsync(manager, manager, SystemRoles.Cashier)).Code.Should().Be("IDENTITY.SELF_MODIFICATION_FORBIDDEN");
        (await SetBranchesAsync(manager, manager, pharmacy.BranchId)).Code.Should().Be("IDENTITY.SELF_MODIFICATION_FORBIDDEN");
        (await SetScopeAsync(pharmacy.Owner, pharmacy.Owner, true)).Code.Should().Be("IDENTITY.SELF_MODIFICATION_FORBIDDEN");

        (await SetRolesAsync(manager, cashier, SystemRoles.Owner)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await SetScopeAsync(manager, cashier, true)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await SetRolesAsync(manager, pharmacist, SystemRoles.Pharmacist, SystemRoles.Cashier)).Status.Should().Be(200);

        (await SetRolesAsync(manager, both, SystemRoles.Inventory)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await SetRolesAsync(manager, pharmacy.Owner, SystemRoles.Cashier)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await SetBranchesAsync(manager, cashier, pharmacy.BranchId, pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await SetBranchesAsync(manager, cashier, pharmacy.BranchId, Guid.NewGuid())).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
        (await SetBranchesAsync(cashier, manager, pharmacy.BranchId)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        var unchanged = await pharmacy.Owner.GetAsync(Url(cashier));
        unchanged["roles"].GetArrayLength().Should().Be(1);
        unchanged["branches"].GetArrayLength().Should().Be(1);
    }

    [Fact] // US-01-15-AC1, AC2, BR-G-30, TS-01-072, TS-01-073, TS-01-074
    public async Task Deactivation_ends_access_at_once_and_reactivation_restores_no_session()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var second = await pharmacy.SignInAsync(user.Id, user.Email);
        await pharmacy.AnonymousAsync("/api/v1/auth/password/forgot", new { email = user.Email });
        var resetToken = await pharmacy.LastTokenAsync(user.Email);
        for (var i = 0; i < 4; i++) await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");

        (await manager.PostAsync(Url(user, "deactivate"), new { reason = " x " }))["errors"].GetProperty("reason")[0].GetString().Should().Be("IDENTITY.REASON_REQUIRED");
        (await manager.PostAsync(Url(user, "deactivate"), new { reason = "Left the pharmacy" })).Status.Should().Be(204);

        (await user.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await second.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await pharmacy.ScalarAsync<bool>("SELECT deactivated_by = @m AND deactivated_at IS NOT NULL AND deactivation_reason = 'Left the pharmacy' FROM identity.users WHERE id = @u", ("u", user.Id), ("m", manager.Id))).Should().BeTrue();
        (await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'IDENTITY.USER_DEACTIVATED' AND entity_id = @u", ("u", user.Id)))
            .Should().Contain("Left the pharmacy").And.Contain("\"revokedSessions\": 2");
        (await pharmacy.AnonymousAsync("/api/v1/auth/password/reset", new { token = resetToken, newPassword = "Delta-Clinic-77" })).Status.Should().Be(400);
        (await manager.PostAsync(Url(user, "deactivate"), new { reason = "Again" })).Code.Should().Be("IDENTITY.INVALID_STATUS_TRANSITION");

        (await manager.PostAsync(Url(user, "reactivate"))).Status.Should().Be(204);
        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(401);
        (await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123")).Status.Should().Be(401, "the four failures before are forgotten");
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(200);
        (await pharmacy.AuditCountAsync("IDENTITY.USER_REACTIVATED", user.Id)).Should().Be(1);
        (await manager.PostAsync(Url(user, "reactivate"))).Code.Should().Be("IDENTITY.INVALID_STATUS_TRANSITION");
    }

    [Fact] // US-01-15-AC3, TS-01-075
    public async Task Status_changes_of_oneself_or_outside_the_scope_are_refused()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var elsewhere = await pharmacy.UserAsync(SystemRoles.Cashier, false, pharmacy.OtherBranchId);
        var body = new { reason = "Because" };

        (await pharmacy.Owner.PostAsync(Url(pharmacy.Owner, "deactivate"), body)).Code.Should().Be("IDENTITY.SELF_MODIFICATION_FORBIDDEN");
        (await manager.PostAsync(Url(pharmacy.Owner, "deactivate"), body)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await manager.PostAsync(Url(elsewhere, "deactivate"), body)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await elsewhere.PostAsync(Url(manager, "deactivate"), body)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.Owner.PostAsync($"/api/v1/users/{Guid.NewGuid()}/deactivate", body)).Code.Should().Be("IDENTITY.USER_NOT_FOUND");
    }
}
