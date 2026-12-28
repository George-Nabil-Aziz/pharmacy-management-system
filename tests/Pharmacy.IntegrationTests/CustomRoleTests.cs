using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Custom roles (US-01-09): management, effect on the holders, and the ways somebody could try to get more access with them.</summary>
public sealed class CustomRoleTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Roles = "/api/v1/roles";
    private static readonly string[] SeniorCashier = ["sales.pos.sell", "sales.sales.read", "sales.returns.create", "sales.returns.approve"];
    private static int _number;

    private static string Unique(string name) => $"{name} {Interlocked.Increment(ref _number)}";

    private static object Body(string name, IEnumerable<string>? permissions = null, decimal? discount = null, string? description = null)
        => new { nameEn = name, nameAr = "دور " + name, description, permissions = permissions ?? SeniorCashier, maxDiscountPercent = discount };

    private async Task<ApiResponse> CreateAsync(IEnumerable<string>? permissions = null, decimal? discount = null, TestUser? by = null)
    {
        var created = await (by ?? pharmacy.Owner).PostAsync(Roles, Body(Unique("Role"), permissions, discount));
        created.Status.Should().Be(201, created.Text);
        return created;
    }

    private Task GiveAsync(Guid userId, Guid roleId)
        => pharmacy.ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) VALUES (@o, @u, @r)", ("o", pharmacy.OrganizationId), ("u", userId), ("r", roleId));

    /// <summary>A user whose only role is a new custom role with these permissions.</summary>
    private async Task<(TestUser User, ApiResponse Role)> HolderAsync(IEnumerable<string> permissions, decimal? discount = null, bool allBranches = false)
    {
        var role = await CreateAsync(permissions, discount);
        var user = await pharmacy.UserAsync(SystemRoles.Cashier, allBranches);
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", user.Id));
        await GiveAsync(user.Id, role.Id);
        return (user, role);
    }

    /// <summary>A manager who may also change roles, as in US-01-09-AC6.</summary>
    private async Task<TestUser> RoleManagerAsync()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        await GiveAsync(manager.Id, (await CreateAsync(["identity.roles.manage"])).Id);
        return manager;
    }

    private static IEnumerable<string?> Permissions(ApiResponse role) => role["permissions"].EnumerateArray().Select(p => p.GetString());

    private async Task<JsonElement> LastAuditAsync(Guid roleId, string column)
        => JsonSerializer.Deserialize<JsonElement>(await pharmacy.ScalarAsync<string>(
            $"SELECT {column}::text FROM platform.audit_logs WHERE action = 'IDENTITY.ROLE_PERMISSIONS_CHANGED' AND entity_id = @r ORDER BY occurred_at DESC, id DESC LIMIT 1", ("r", roleId)));

    [Fact] // US-01-09-AC1, TS-01-041
    public async Task An_owner_creates_a_role_with_chosen_permissions()
    {
        var created = await pharmacy.Owner.PostAsync(Roles, new { nameEn = "Senior Cashier", nameAr = "كاشير أول", description = "Approves returns", permissions = SeniorCashier });

        created.Status.Should().Be(201, created.Text);
        created.ETag.Should().NotBeNullOrEmpty();
        created["isSystem"].GetBoolean().Should().BeFalse();
        created["systemCode"].ValueKind.Should().Be(JsonValueKind.Null);
        Permissions(created).Should().BeEquivalentTo(SeniorCashier);
        (await LastAuditAsync(created.Id, "after_json")).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).Should().BeEquivalentTo(SeniorCashier);

        var read = await pharmacy.Owner.GetAsync($"{Roles}/{created.Id}");
        read["description"].GetString().Should().Be("Approves returns");
        read.ETag.Should().Be(created.ETag);
        (await pharmacy.Owner.GetAsync(Roles)).Body.EnumerateArray().Should().Contain(r => r.GetProperty("id").GetGuid() == created.Id);
    }

    [Fact] // US-01-09-AC2, TS-01-041
    public async Task A_clone_has_the_permissions_of_its_source()
    {
        var cashier = await pharmacy.RoleIdAsync(SystemRoles.Cashier);

        var clone = await pharmacy.Owner.PostAsync($"{Roles}/{cashier}/clone", new { nameEn = "Cashier Plus", nameAr = "كاشير بلس" });

        clone.Status.Should().Be(201, clone.Text);
        Permissions(clone).Should().BeEquivalentTo(SystemRoles.PermissionsOf(SystemRoles.Cashier));
        clone["clonedFromRoleId"].GetGuid().Should().Be(cashier);
        clone["isSystem"].GetBoolean().Should().BeFalse();
        clone["maxDiscountPercent"].GetDecimal().Should().Be(5, "the limit of a cashier in the settings");

        // A clone of a clone works too, and survives the deletion of its source.
        var second = await pharmacy.Owner.PostAsync($"{Roles}/{clone.Id}/clone", new { nameEn = "Cashier Plus Plus", nameAr = "كاشير بلس بلس" });
        second["clonedFromRoleId"].GetGuid().Should().Be(clone.Id);
        (await pharmacy.Owner.DeleteAsync($"{Roles}/{clone.Id}", clone.ETag)).Status.Should().Be(204);
        var orphan = await pharmacy.Owner.GetAsync($"{Roles}/{second.Id}");
        orphan["clonedFromRoleId"].ValueKind.Should().Be(JsonValueKind.Null);
        Permissions(orphan).Should().BeEquivalentTo(SystemRoles.PermissionsOf(SystemRoles.Cashier));

        (await pharmacy.Owner.PostAsync($"{Roles}/{Guid.NewGuid()}/clone", new { nameEn = "Nothing", nameAr = "لا شيء" })).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
    }

    [Fact] // US-01-09-AC3, TS-01-042: no cache, so there is nothing to wait for on another node either
    public async Task A_change_applies_to_the_next_request_of_every_holder()
    {
        var (user, role) = await HolderAsync(["identity.roles.read", "sales.returns.approve"]);
        (await user.GetAsync(Roles)).Status.Should().Be(200);

        var changed = await pharmacy.Owner.PutAsync($"{Roles}/{role.Id}", Body(Unique("Changed"), ["identity.roles.read"]), role.ETag);

        changed.Status.Should().Be(200, changed.Text);
        changed.ETag.Should().NotBe(role.ETag);
        (await user.GetAsync("/api/v1/auth/me"))["permissions"].EnumerateArray().Select(p => p.GetString()).Should().Equal("identity.roles.read");
        (await LastAuditAsync(role.Id, "before_json")).GetProperty("permissions").GetArrayLength().Should().Be(2);
        (await LastAuditAsync(role.Id, "after_json")).GetProperty("permissions").GetArrayLength().Should().Be(1);

        await pharmacy.Owner.PutAsync($"{Roles}/{role.Id}", Body(Unique("Changed"), ["sales.returns.approve"]), changed.ETag);
        (await user.GetAsync(Roles)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // US-01-09-AC4, TS-01-043
    public async Task A_stale_or_missing_version_is_refused()
    {
        var role = await CreateAsync();
        (await pharmacy.Owner.PutAsync($"{Roles}/{role.Id}", Body(Unique("Second")), role.ETag)).Status.Should().Be(200);

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete })
        {
            var stale = await pharmacy.Owner.SendAsync(method, $"{Roles}/{role.Id}", Body(Unique("Third")), role.ETag);
            (stale.Status, stale.Code).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));
            var missing = await pharmacy.Owner.SendAsync(method, $"{Roles}/{role.Id}", Body(Unique("Third")));
            (missing.Status, missing.Code).Should().Be((428, "COMMON.PRECONDITION_REQUIRED"));
        }
    }

    [Fact] // US-01-09-AC4: of two simultaneous changes one wins
    public async Task Two_simultaneous_changes_do_not_overwrite_each_other()
    {
        var role = await CreateAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => pharmacy.Owner.PutAsync($"{Roles}/{role.Id}", Body(Unique("Race")), role.ETag)));

        answers.Count(a => a.Status == 200).Should().Be(1);
        answers.Where(a => a.Status != 200).Should().OnlyContain(a => a.Status == 412);
    }

    [Fact] // US-01-09-AC5, TS-01-044
    public async Task Only_a_role_that_nobody_holds_is_deleted()
    {
        var (_, used) = await HolderAsync(SeniorCashier);
        var unused = await CreateAsync();

        var refused = await pharmacy.Owner.DeleteAsync($"{Roles}/{used.Id}", used.ETag);
        (refused.Status, refused.Code).Should().Be((409, "IDENTITY.ROLE_IN_USE"));
        (await pharmacy.Owner.DeleteAsync($"{Roles}/{unused.Id}", unused.ETag)).Status.Should().Be(204);

        (await pharmacy.Owner.GetAsync($"{Roles}/{unused.Id}")).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
        (await LastAuditAsync(unused.Id, "before_json")).GetProperty("permissions").GetArrayLength().Should().Be(4);
    }

    [Fact] // US-01-09-AC5: a role is never lost under a user who gets it at the same moment
    public async Task Deleting_a_role_while_it_is_being_assigned_has_one_winner()
    {
        for (var round = 0; round < 8; round++)
        {
            var role = await CreateAsync();
            var user = await pharmacy.UserAsync(SystemRoles.Cashier);
            var version = (await pharmacy.Owner.GetAsync($"/api/v1/users/{user.Id}")).ETag;

            var assign = pharmacy.Owner.PutAsync($"/api/v1/users/{user.Id}/roles", new { roleIds = new[] { role.Id } }, version);
            var delete = pharmacy.Owner.DeleteAsync($"{Roles}/{role.Id}", role.ETag);
            var (assigned, deleted) = (await assign, await delete);

            ((assigned.Status, deleted.Status) is (200, 409) or (404, 204)).Should().BeTrue($"{assigned.Text} {deleted.Text}");
        }
    }

    [Fact] // US-01-09-AC6, TS-01-045
    public async Task Nobody_puts_a_permission_into_a_role_that_they_do_not_hold()
    {
        var manager = await RoleManagerAsync();
        var name = Unique("Escalation");

        var refused = await manager.PostAsync(Roles, Body(name, ["inventory.adjustments.approve", "settings.organization.manage"]));

        (refused.Status, refused.Code).Should().Be((403, "IDENTITY.PRIVILEGE_ESCALATION"));
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.roles WHERE name_en = @n", ("n", name))).Should().Be(0);
        (await manager.PostAsync(Roles, Body(name, ["inventory.adjustments.approve"]))).Status.Should().Be(201);
    }

    [Fact] // US-01-09-AC6 and edge cases, BR-01-009
    public async Task A_role_does_not_help_its_manager_to_more_access()
    {
        var manager = await RoleManagerAsync();

        // Cloning: a pharmacist may dispense, a manager not, although the manager may appoint pharmacists.
        foreach (var source in new[] { SystemRoles.Owner, SystemRoles.Pharmacist })
        {
            (await manager.PostAsync($"{Roles}/{await pharmacy.RoleIdAsync(source)}/clone", new { nameEn = Unique("Clone"), nameAr = Unique("نسخة") })).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        }

        // Adding a permission to the role they hold themselves.
        var ownRole = await pharmacy.ScalarAsync<Guid>("SELECT r.id FROM identity.user_roles u JOIN identity.roles r ON r.id = u.role_id WHERE u.user_id = @u AND NOT r.is_system", ("u", manager.Id));
        var own = await manager.GetAsync($"{Roles}/{ownRole}");
        (await manager.PutAsync($"{Roles}/{ownRole}", Body(Unique("Own"), ["identity.roles.manage", "settings.organization.manage"]), own.ETag)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");

        // Weakening a role that has more than they hold.
        var stronger = await CreateAsync(["settings.organization.manage", "sales.pos.sell"]);
        (await manager.PutAsync($"{Roles}/{stronger.Id}", Body(Unique("Weaker"), ["sales.pos.sell"]), stronger.ETag)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await manager.DeleteAsync($"{Roles}/{stronger.Id}", stronger.ETag)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");

        // Giving it to somebody.
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var version = (await manager.GetAsync($"/api/v1/users/{cashier.Id}")).ETag;
        (await manager.PutAsync($"/api/v1/users/{cashier.Id}/roles", new { roleIds = new[] { stronger.Id } }, version)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await manager.PostAsync("/api/v1/users", new { email = "stronger@example.eg", fullName = "Stronger User", roleIds = new[] { stronger.Id }, branches = new[] { new { branchId = pharmacy.BranchId, isDefault = true } } }))
            .Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");

        // A higher discount than their own (20 % for a manager).
        (await manager.PostAsync(Roles, Body(Unique("Discounts"), ["sales.discounts.apply"], 20.01m))).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await manager.PostAsync(Roles, Body(Unique("Discounts"), ["sales.discounts.apply"], 20m))).Status.Should().Be(201);
    }

    [Fact] // Edge case of US-01-09: allowed, and it applies at once
    public async Task Whoever_removes_the_permission_from_their_own_role_loses_it()
    {
        var (user, role) = await HolderAsync(["identity.roles.manage", "identity.roles.read"]);

        (await user.PutAsync($"{Roles}/{role.Id}", Body(Unique("Less"), ["identity.roles.read"]), role.ETag)).Status.Should().Be(200);

        (await user.PostAsync(Roles, Body(Unique("After"), ["identity.roles.read"]))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // Taking over the account of somebody with more access would be an escalation too
    public async Task A_custom_help_desk_role_cannot_take_over_a_stronger_account()
    {
        var (helpDesk, _) = await HolderAsync(["identity.users.read", "identity.users.reset-password", "sales.pos.sell"]);
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var (weaker, _) = await HolderAsync(["sales.pos.sell"]);

        (await helpDesk.PostAsync($"/api/v1/users/{manager.Id}/password-reset", new { mode = "temporaryPassword" })).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await helpDesk.PostAsync($"/api/v1/users/{manager.Id}/password-reset", new { mode = "email" })).Status.Should().Be(202, "the link goes to the user");
        (await helpDesk.PostAsync($"/api/v1/users/{weaker.Id}/password-reset", new { mode = "temporaryPassword" })).Status.Should().Be(200);

        // Unchanged for managers, who may appoint these roles.
        var other = await pharmacy.UserAsync(SystemRoles.Manager);
        foreach (var role in new[] { SystemRoles.Manager, SystemRoles.Pharmacist, SystemRoles.Cashier, SystemRoles.Inventory, SystemRoles.Accountant })
        {
            (await other.PostAsync($"/api/v1/users/{(await pharmacy.UserAsync(role)).Id}/password-reset", new { mode = "temporaryPassword" })).Status.Should().Be(200, role);
        }
    }

    [Fact] // BR-01-009, BR-06-009: the limit of a system role is in the settings (20 % for a manager), and counts like that of a custom role
    public async Task A_copy_of_the_manager_without_discounts_makes_no_manager_with_them()
    {
        var permissions = SystemRoles.PermissionsOf(SystemRoles.Manager);
        var (deputy, _) = await HolderAsync(permissions, 19.99m);
        var (equal, _) = await HolderAsync(permissions, 20m);
        var managerRole = await pharmacy.RoleIdAsync(SystemRoles.Manager);
        object New(string email) => new { email, fullName = "New Manager", roleIds = new[] { managerRole }, branches = new[] { new { branchId = pharmacy.BranchId, isDefault = true } } };
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var cashier = await pharmacy.UserAsync(SystemRoles.Accountant);
        async Task<ApiResponse> AppointAsync(TestUser by) => await by.PutAsync($"/api/v1/users/{cashier.Id}/roles", new { roleIds = new[] { managerRole } }, (await by.GetAsync($"/api/v1/users/{cashier.Id}")).ETag);

        (await deputy.PostAsync("/api/v1/users", New("deputy.made@example.eg"))).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await deputy.PostAsync("/api/v1/users/invitations", New("deputy.invited@example.eg"))).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await AppointAsync(deputy)).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await deputy.PostAsync($"/api/v1/users/{manager.Id}/password-reset", new { mode = "temporaryPassword" })).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
        (await deputy.DeleteAsync($"/api/v1/users/{manager.Id}/mfa")).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");

        (await AppointAsync(equal)).Status.Should().Be(200);
        (await equal.PostAsync($"/api/v1/users/{manager.Id}/password-reset", new { mode = "temporaryPassword" })).Status.Should().Be(200);

        // The same for the limit of a custom role.
        var (generous, _) = await HolderAsync(["sales.pos.sell"], 50m);
        (await equal.PostAsync($"/api/v1/users/{generous.Id}/password-reset", new { mode = "temporaryPassword" })).Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
    }

    [Fact] // US-01-09-AC7, TS-01-045
    public async Task A_pharmacist_does_not_manage_roles()
        => (await (await pharmacy.UserAsync(SystemRoles.Pharmacist)).PostAsync(Roles, Body(Unique("Role")))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

    [Fact] // US-01-09-AC8, TS-01-046
    public async Task Names_are_unique_and_the_permissions_must_exist()
    {
        await pharmacy.Owner.PostAsync(Roles, new { nameEn = "Night Shift", nameAr = "وردية الليل", permissions = SeniorCashier });

        foreach (var (en, ar) in new[] { ("night shift", "اسم آخر"), ("Other name", "وردية الليل"), ("CASHIER", "اسم ثالث") })
        {
            var duplicate = await pharmacy.Owner.PostAsync(Roles, new { nameEn = en, nameAr = ar, permissions = SeniorCashier });
            (duplicate.Status, duplicate.Code).Should().Be((409, "IDENTITY.ROLE_NAME_EXISTS"), en);
        }

        async Task RefusedAsync(object body, string field, string code)
        {
            var refused = await pharmacy.Owner.PostAsync(Roles, body);
            (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
            refused["errors"].GetProperty(field)[0].GetString().Should().Be(code);
        }

        await RefusedAsync(Body(Unique("Role"), ["sales.pos.fly"]), "permissions", "IDENTITY.UNKNOWN_PERMISSION");
        await RefusedAsync(Body(Unique("Role"), ["org.platform-organizations.read"]), "permissions", "IDENTITY.UNKNOWN_PERMISSION"); // never for a role of a pharmacy
        await RefusedAsync(Body(Unique("Role"), []), "permissions", "IDENTITY.ROLE_PERMISSIONS_REQUIRED");
        await RefusedAsync(new { nameEn = " a ", nameAr = "دور", permissions = SeniorCashier }, "nameEn", "IDENTITY.ROLE_NAME_INVALID");
        await RefusedAsync(new { nameEn = Unique("Role"), nameAr = new string('د', 61), permissions = SeniorCashier }, "nameAr", "IDENTITY.ROLE_NAME_INVALID");
        await RefusedAsync(Body(Unique("Role"), discount: 100.01m), "maxDiscountPercent", "IDENTITY.ROLE_DISCOUNT_INVALID");
        await RefusedAsync(Body(Unique("Role"), discount: 1.001m), "maxDiscountPercent", "IDENTITY.ROLE_DISCOUNT_INVALID");
        await RefusedAsync(Body(Unique("Role"), description: new string('x', 301)), "description", "COMMON.TOO_LONG");
        await RefusedAsync(new { nameEn = Unique("Role"), nameAr = "دور بلا صلاحيات", permissions = new string?[] { null } }, "permissions", "IDENTITY.UNKNOWN_PERMISSION");
    }

    [Fact] // US-01-09-AC8: two at once
    public async Task Two_simultaneous_roles_with_one_name_give_one_role()
    {
        var name = Unique("Twin");
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync(Roles, Body(name))));

        answers.Count(a => a.Status == 201).Should().Be(1);
        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Code == "IDENTITY.ROLE_NAME_EXISTS");
    }

    [Fact] // Authorization rule of US-01-09, TS-01-045: also for a role of another organization in the list of a user
    public async Task A_role_of_another_organization_does_not_exist()
    {
        var (organization, role) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await pharmacy.ExecuteAsync("INSERT INTO identity.roles (id, organization_id, name_en, name_ar, is_system) VALUES (@r, @o, 'Foreign', 'أجنبي', false)", ("r", role), ("o", organization));

        (await pharmacy.Owner.GetAsync($"{Roles}/{role}")).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
        (await pharmacy.Owner.PutAsync($"{Roles}/{role}", Body(Unique("Role")), "\"1\"")).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
        (await pharmacy.Owner.DeleteAsync($"{Roles}/{role}", "\"1\"")).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
        (await pharmacy.Owner.PostAsync($"{Roles}/{role}/clone", new { nameEn = Unique("Role"), nameAr = Unique("دور") })).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await pharmacy.Owner.PutAsync($"/api/v1/users/{user.Id}/roles", new { roleIds = new[] { role } }, (await pharmacy.Owner.GetAsync($"/api/v1/users/{user.Id}")).ETag)).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
    }

    [Fact] // US-01-09, US-01-11, US-01-14: users and invitations
    public async Task A_custom_role_is_given_to_users_and_invited_users()
    {
        var role = await CreateAsync(["sales.pos.sell"]);
        var branches = new[] { new { branchId = pharmacy.BranchId, isDefault = true } };

        var invited = await pharmacy.Owner.PostAsync("/api/v1/users/invitations", new { email = "custom.invited@example.eg", fullName = "Custom Invited", roleIds = new[] { role.Id }, branches });
        invited.Status.Should().Be(201, invited.Text);
        var user = await pharmacy.UserAsync(SystemRoles.Accountant);
        var changed = await pharmacy.Owner.PutAsync($"/api/v1/users/{user.Id}/roles", new { roleIds = new[] { role.Id } }, (await pharmacy.Owner.GetAsync($"/api/v1/users/{user.Id}")).ETag);

        changed["roles"][0].GetProperty("id").GetGuid().Should().Be(role.Id);
        (await user.GetAsync("/api/v1/auth/me"))["permissions"].EnumerateArray().Select(p => p.GetString()).Should().Equal("sales.pos.sell");
        (await pharmacy.Owner.GetAsync($"/api/v1/users?roleId={role.Id}"))["totalCount"].GetInt32().Should().Be(2);
        (await pharmacy.Owner.GetAsync($"{Roles}/{role.Id}"))["userCount"].GetInt32().Should().Be(2);
    }

    [Fact] // BR-01-007, BR-01-009: a role with every permission is still not the owner
    public async Task A_role_with_every_permission_does_not_make_an_owner()
    {
        var clone = await pharmacy.Owner.PostAsync($"{Roles}/{await pharmacy.RoleIdAsync(SystemRoles.Owner)}/clone", new { nameEn = Unique("Everything"), nameAr = Unique("كل شيء") });
        clone.Status.Should().Be(201, clone.Text);
        var deputy = await pharmacy.UserAsync(SystemRoles.Cashier, allBranches: true);
        await GiveAsync(deputy.Id, clone.Id);

        var owner = await pharmacy.Owner.GetAsync($"/api/v1/users/{pharmacy.OwnerId}");
        (await deputy.PostAsync($"/api/v1/users/{pharmacy.OwnerId}/deactivate", new { reason = "take over" })).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        (await deputy.PutAsync($"/api/v1/users/{pharmacy.OwnerId}/roles", new { roleIds = new[] { clone.Id } }, owner.ETag)).Code.Should().Be("IDENTITY.USER_OUTSIDE_SCOPE");
        var other = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await deputy.PutAsync($"/api/v1/users/{other.Id}/roles", new { roleIds = new[] { await pharmacy.RoleIdAsync(SystemRoles.Owner) } }, (await deputy.GetAsync($"/api/v1/users/{other.Id}")).ETag))
            .Code.Should().Be("IDENTITY.PRIVILEGE_ESCALATION");
    }

    [Fact] // Override by permission (US-01-17), and the discount limit of a custom role (BR-06-009)
    public async Task A_holder_of_a_custom_role_approves_what_the_role_allows()
    {
        var (approver, role) = await HolderAsync(["sales.sales.void"]);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        Task<ApiResponse> AskAsync(string permission, string context) => cashier.PostAsync($"/api/v1/branches/{pharmacy.BranchId}/auth/override",
            new { overriderEmail = approver.Email, password = TestPharmacy.Password, permission, contextType = context, contextHash = new string('a', 64) });

        (await AskAsync("sales.sales.void", "SaleVoid")).Status.Should().Be(200);
        (await AskAsync("sales.returns.approve", "ReturnApproval")).Code.Should().Be("IDENTITY.OVERRIDE_DENIED");

        await pharmacy.Owner.PutAsync($"{Roles}/{role.Id}", Body(Unique("Approver"), ["sales.returns.approve"]), role.ETag);
        (await AskAsync("sales.sales.void", "SaleVoid")).Code.Should().Be("IDENTITY.OVERRIDE_DENIED");
    }

    [Fact] // FR-10-019: recipients by permission
    public async Task A_holder_of_a_custom_role_gets_the_notifications_their_role_is_about()
    {
        var (approver, _) = await HolderAsync(["notifications.read", "sales.returns.approve"]);
        var (seller, _) = await HolderAsync(["notifications.read", "sales.pos.sell"]);
        var (deaf, _) = await HolderAsync(["sales.returns.approve"]);
        using var scope = pharmacy.Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await scope.ServiceProvider.GetRequiredService<IDomainEventPublisher>().PublishAsync(new NotificationRequested(s.Transaction!, pharmacy.OrganizationId, pharmacy.BranchId, NotificationType.ReturnPendingApproval,
                new Dictionary<string, object?> { ["userName"] = "A", ["invoiceNumber"] = "B", ["amount"] = 1m }), default);
            return Pharmacy.BuildingBlocks.Domain.Result.Success();
        });

        Task<long> ReceivedAsync(TestUser user) => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients WHERE user_id = @u", ("u", user.Id));
        (await ReceivedAsync(approver)).Should().Be(1);
        (await ReceivedAsync(seller)).Should().Be(0);
        (await ReceivedAsync(deaf)).Should().Be(0);
    }
}
