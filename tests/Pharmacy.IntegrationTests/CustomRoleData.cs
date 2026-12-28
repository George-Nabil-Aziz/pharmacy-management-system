using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

internal static class CustomRoleData
{
    /// <summary>A user whose only role is a custom role with exactly these permissions.</summary>
    public static async Task<TestUser> CustomUserAsync(this TestPharmacy pharmacy, params string[] permissions)
    {
        var (role, name) = (Guid.CreateVersion7(), $"Test {Guid.NewGuid():N}");
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("""
            INSERT INTO identity.roles (id, organization_id, name_en, name_ar, is_system) VALUES (@r, @o, @n, @n, false);
            INSERT INTO identity.role_permissions (organization_id, role_id, permission_code) SELECT @o, @r, p FROM unnest(@p) p;
            DELETE FROM identity.user_roles WHERE user_id = @u;
            INSERT INTO identity.user_roles (organization_id, user_id, role_id) VALUES (@o, @u, @r);
            """, ("r", role), ("o", pharmacy.OrganizationId), ("n", name), ("p", permissions), ("u", user.Id));
        return user;
    }
}
