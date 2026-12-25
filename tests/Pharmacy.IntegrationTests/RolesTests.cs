using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class RolesTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    [Fact] // US-01-08-AC1, TS-01-037
    public async Task The_permission_catalog_is_grouped_by_module_with_both_languages()
    {
        var response = await pharmacy.Owner.GetAsync("/api/v1/permissions");

        response.Status.Should().Be(200);
        var permissions = response.Body.EnumerateArray().SelectMany(g => g.GetProperty("permissions").EnumerateArray()).ToList();
        permissions.Select(p => p.GetProperty("code").GetString()).Should().BeEquivalentTo(PermissionCatalog.OrganizationPermissions.Select(p => p.Code));
        foreach (var name in new[] { "module", "nameEn", "nameAr", "descriptionEn", "descriptionAr" })
        {
            permissions.Should().OnlyContain(p => p.GetProperty(name).GetString()!.Length > 0, name);
        }

        permissions.Where(p => p.GetProperty("isOverrideEligible").GetBoolean()).Select(p => p.GetProperty("code").GetString())
            .Should().BeEquivalentTo("sales.discounts.override", "sales.sales.void", "sales.returns.approve", "patients.allergy-alerts.acknowledge");
    }

    [Fact] // US-01-08-AC2, TS-01-038
    public async Task Provisioning_creates_the_six_system_roles_and_the_owner_holds_everything()
    {
        var roles = (await pharmacy.Owner.GetAsync("/api/v1/roles")).Body.EnumerateArray().ToList();
        roles.Select(r => r.GetProperty("systemCode").GetString()).Should().BeEquivalentTo(SystemRoles.All.Select(r => r.Code));

        foreach (var role in roles)
        {
            var detail = await pharmacy.Owner.GetAsync($"/api/v1/roles/{role.GetProperty("id").GetGuid()}");
            detail["permissions"].EnumerateArray().Select(p => p.GetString()).Should().BeEquivalentTo(SystemRoles.PermissionsOf(role.GetProperty("systemCode").GetString()!));
        }

        var me = await pharmacy.Owner.GetAsync("/api/v1/auth/me");
        me["permissions"].GetArrayLength().Should().Be(PermissionCatalog.OrganizationPermissions.Count);
        me["branches"].GetArrayLength().Should().Be(2);
    }

    [Fact] // US-01-08-AC3, AC4, TS-01-039
    public async Task System_roles_are_immutable_and_unknown_roles_are_not_found()
    {
        var id = (await pharmacy.Owner.GetAsync("/api/v1/roles")).Body[0].GetProperty("id").GetGuid();

        (await pharmacy.Owner.PutAsync($"/api/v1/roles/{id}", new { nameEn = "X" })).Code.Should().Be("IDENTITY.SYSTEM_ROLE_IMMUTABLE");
        (await pharmacy.Owner.DeleteAsync($"/api/v1/roles/{id}")).Status.Should().Be(409);
        (await pharmacy.Owner.GetAsync($"/api/v1/roles/{Guid.NewGuid()}")).Code.Should().Be("IDENTITY.ROLE_NOT_FOUND");
    }
}
