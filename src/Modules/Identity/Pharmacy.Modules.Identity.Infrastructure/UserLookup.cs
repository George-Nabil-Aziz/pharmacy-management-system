using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Users for other modules (audit names, notification recipients and their addresses).</summary>
public sealed class UserLookup(Db db) : IUserDirectory, IUserContacts
{
    public async Task<IReadOnlyList<UserContact>> ListAsync(Guid organizationId, IReadOnlyCollection<Guid> userIds, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var s = transaction is null ? await db.OpenAsync(cancellationToken) : DbSession.Join(transaction, cancellationToken);
        return await s.QueryAsync("SELECT id, full_name, email, email_confirmed_at IS NOT NULL, preferred_language FROM identity.users WHERE organization_id = @o AND id = ANY(@ids) AND status IN ('Active', 'Locked')",
            r => new UserContact(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4)), ("o", organizationId), ("ids", userIds.ToArray()));
    }

    public async Task<IReadOnlyList<UserInfo>> ListAsync(Guid organizationId, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var s = transaction is null ? await db.OpenAsync(cancellationToken) : DbSession.Join(transaction, cancellationToken);
        return await s.QueryAsync($"""
            SELECT u.id, u.full_name, u.status IN ('Active', 'Locked'), u.all_branches, -- a lockout is temporary
                   {RoleAccess.Columns},
                   ARRAY(SELECT b.branch_id FROM identity.user_branches b WHERE b.user_id = u.id) AS branch_ids,
                   ARRAY(SELECT r.id FROM identity.user_roles ur JOIN identity.roles r ON r.id = ur.role_id WHERE ur.user_id = u.id AND NOT r.is_system) AS custom_role_ids
            FROM identity.users u WHERE u.organization_id = @o ORDER BY u.full_name, u.id
            """, r =>
        {
            var access = RoleAccess.Read(r);
            return new UserInfo(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), access.Roles, access.Permissions, r.GetBoolean(3), r.Get<Guid[]>("branch_ids")!.ToHashSet())
            {
                CustomRolePermissions = access.CustomPermissions.ToHashSet(StringComparer.Ordinal),
                CustomRoleIds = r.Get<Guid[]>("custom_role_ids")!.ToHashSet(),
            };
        }, ("o", organizationId));
    }

    public async Task<IReadOnlyList<RoleInfo>> ListRolesAsync(Guid organizationId, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var s = transaction is null ? await db.OpenAsync(cancellationToken) : DbSession.Join(transaction, cancellationToken);
        return [.. (await RoleStore.ListAsync(s, organizationId)).Select(r => new RoleInfo(r.Id, r.SystemCode, r.NameEn, r.NameAr, r.Permissions))];
    }
}
