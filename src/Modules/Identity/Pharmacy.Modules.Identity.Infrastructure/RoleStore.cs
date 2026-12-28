using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record RoleRow(Guid Id, string? SystemCode, string NameEn, string NameAr, bool IsSystem)
{
    public string? Description { get; init; }

    public Guid? ClonedFromRoleId { get; init; }

    /// <summary>Only of custom roles. The limits of system roles are in the setting <c>RoleDiscountLimits</c>.</summary>
    public decimal MaxDiscountPercent { get; init; }

    public long UserCount { get; init; }

    public string ETag { get; init; } = "";

    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>();
}

/// <summary>Roles of the organization (US-01-08, US-01-09).</summary>
public static class RoleStore
{
    private const string Columns = """
        SELECT r.id, r.system_code, r.name_en, r.name_ar, r.is_system, r.description, r.cloned_from_role_id, r.max_discount_percent, r.xmin::text AS etag,
               ARRAY(SELECT p.permission_code::text FROM identity.role_permissions p WHERE p.role_id = r.id) AS permissions,
               (SELECT count(*) FROM identity.user_roles ur WHERE ur.role_id = r.id) AS user_count
        FROM identity.roles r WHERE r.organization_id = @o
        """;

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

    /// <summary>The system roles first, then the custom ones by name.</summary>
    public static Task<List<RoleRow>> ListAsync(DbSession s, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.QueryAsync(Columns + " ORDER BY r.is_system DESC, CASE WHEN r.is_system THEN r.created_at END, lower(r.name_en)", Map, ("o", organizationId));
    }

    public static Task<RoleRow?> FindAsync(DbSession s, Guid organizationId, Guid roleId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.FirstAsync(Columns + " AND r.id = @id", Map, ("o", organizationId), ("id", roleId));
    }

    /// <summary>The roles that will be given to a user. Until the end of the transaction nobody can delete them or change their permissions.</summary>
    internal static async Task<List<RoleRow>> LockForGrantAsync(DbSession s, Guid organizationId, Guid[] roleIds)
    {
        await s.ExecuteAsync("SELECT 1 FROM identity.roles WHERE organization_id = @o AND id = ANY (@ids) ORDER BY id FOR SHARE", ("o", organizationId), ("ids", roleIds));
        return await s.QueryAsync(Columns + " AND r.id = ANY (@ids)", Map, ("o", organizationId), ("ids", roleIds));
    }

    private static RoleRow Map(NpgsqlDataReader r)
    {
        var systemCode = r.Get<string>("system_code");
        return new RoleRow(r.Get<Guid>("id"), systemCode, r.Get<string>("name_en")!, r.Get<string>("name_ar")!, r.Get<bool>("is_system"))
        {
            Description = r.Get<string>("description"),
            ClonedFromRoleId = r.Get<Guid?>("cloned_from_role_id"),
            MaxDiscountPercent = r.Get<decimal>("max_discount_percent"),
            UserCount = r.Get<long>("user_count"),
            ETag = r.ETag(),
            Permissions = systemCode is null ? r.Get<string[]>("permissions")!.Where(PermissionCatalog.IsForOrganizations).ToHashSet(StringComparer.Ordinal) : SystemRoles.PermissionsOf(systemCode),
        };
    }
}
