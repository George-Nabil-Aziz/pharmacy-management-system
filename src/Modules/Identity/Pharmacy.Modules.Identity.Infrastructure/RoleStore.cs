using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record RoleRow(Guid Id, string? SystemCode, string NameEn, string NameAr, bool IsSystem)
{
    /// <summary>Permission codes of the role. Only system roles exist until custom roles are added (US-01-09).</summary>
    public IReadOnlySet<string> Permissions => SystemCode is null ? new HashSet<string>() : SystemRoles.PermissionsOf(SystemCode);
}

/// <summary>Roles of the organization (US-01-08).</summary>
public static class RoleStore
{
    private const string Columns = "SELECT id, system_code, name_en, name_ar, is_system FROM identity.roles WHERE organization_id = @o";

    /// <summary>Creates the six system roles for a new organization, on the provisioning transaction.</summary>
    public static async Task SeedSystemRolesAsync(DbSession s, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(s);
        foreach (var role in SystemRoles.All)
        {
            await s.ExecuteAsync("INSERT INTO identity.roles (id, organization_id, system_code, name_en, name_ar, is_system) VALUES (@id, @o, @c, @en, @ar, true)",
                ("id", Guid.CreateVersion7()), ("o", organizationId), ("c", role.Code), ("en", role.NameEn), ("ar", role.NameAr));
        }
    }

    public static Task<int> AssignSystemRoleAsync(DbSession s, Guid organizationId, Guid userId, string systemCode)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT @o, @u, id FROM identity.roles WHERE organization_id = @o AND system_code = @c",
            ("o", organizationId), ("u", userId), ("c", systemCode));
    }

    public static Task<List<RoleRow>> ListAsync(DbSession s, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.QueryAsync(Columns + " ORDER BY created_at, name_en", Map, ("o", organizationId));
    }

    public static Task<RoleRow?> FindAsync(DbSession s, Guid organizationId, Guid roleId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.FirstAsync(Columns + " AND id = @id", Map, ("o", organizationId), ("id", roleId));
    }

    private static RoleRow Map(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4));
}
