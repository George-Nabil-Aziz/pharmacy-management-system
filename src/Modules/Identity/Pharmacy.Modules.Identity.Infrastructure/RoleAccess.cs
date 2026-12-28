using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>What the roles of one user allow: the permissions of system roles are in code, those of custom roles in the database (US-01-09).</summary>
/// <param name="SystemRoleCodes">OWNER, MANAGER, ...; custom roles have no code.</param>
/// <param name="CustomPermissions">Of all custom roles of the user together.</param>
/// <param name="CustomDiscountPercent">The highest discount limit of the custom roles; the limits of system roles are a setting.</param>
internal sealed record RoleAccess(string[] SystemRoleCodes, string[] CustomPermissions, decimal CustomDiscountPercent)
{
    /// <summary>Three columns for a query in which <c>u</c> is <c>identity.users</c>.</summary>
    public const string Columns = """
        ARRAY(SELECT r.system_code::text FROM identity.user_roles ur JOIN identity.roles r ON r.id = ur.role_id WHERE ur.user_id = u.id AND r.system_code IS NOT NULL) AS system_roles,
        ARRAY(SELECT DISTINCT p.permission_code::text FROM identity.user_roles ur JOIN identity.role_permissions p ON p.role_id = ur.role_id WHERE ur.user_id = u.id) AS custom_permissions,
        (SELECT max(r.max_discount_percent) FROM identity.user_roles ur JOIN identity.roles r ON r.id = ur.role_id WHERE ur.user_id = u.id AND NOT r.is_system) AS custom_discount
        """;

    /// <summary>A permission that a release removed from the catalog no longer counts, although a role may still have its row.</summary>
    public static RoleAccess Read(NpgsqlDataReader r)
        => new(r.Get<string[]>("system_roles")!, [.. r.Get<string[]>("custom_permissions")!.Where(PermissionCatalog.IsForOrganizations)], r.Get<decimal?>("custom_discount") ?? 0);

    public IReadOnlySet<string> Permissions { get; } = SystemRoleCodes.SelectMany(SystemRoles.PermissionsOf).Concat(CustomPermissions).ToHashSet(StringComparer.Ordinal);

    public IReadOnlySet<string> Roles { get; } = SystemRoleCodes.ToHashSet(StringComparer.Ordinal);
}
