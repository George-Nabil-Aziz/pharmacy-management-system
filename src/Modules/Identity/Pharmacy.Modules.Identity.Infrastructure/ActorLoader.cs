using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// A lockout blocks new sign-ins only; it does not end the sessions of the legitimate user (US-01-07).
/// Reads status, roles and branch scope from the database on every request. That is one indexed query on a single
/// server, so no cache is needed and a role, branch or status change takes effect immediately.
/// </summary>
public sealed class ActorLoader(Db db, IBranchDirectory branches) : IActorLoader
{
    private sealed record UserRow(Guid OrganizationId, string FullName, bool AllBranches, bool MustChangePassword, string[] Roles, Guid[] BranchIds, Guid? DefaultBranchId);

    public Task<Actor?> LoadAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) => FindAsync(userId, sessionId, cancellationToken);

    public Task<Actor?> LoadAsync(Guid userId, CancellationToken cancellationToken) => FindAsync(userId, null, cancellationToken);

    private async Task<Actor?> FindAsync(Guid userId, Guid? sessionId, CancellationToken cancellationToken)
    {
        // The branches are read on another connection, so this one is returned first: a request that holds one connection
        // while waiting for a second can exhaust the pool under load.
        var user = await FindUserAsync(userId, sessionId, cancellationToken);
        if (user is null)
        {
            return null;
        }

        var all = await branches.ListAsync(user.OrganizationId, cancellationToken);
        var scope = all.Where(b => b.IsActive && (user.AllBranches || user.BranchIds.Contains(b.Id))).ToList();
        var defaultId = scope.FirstOrDefault(b => b.Id == user.DefaultBranchId)?.Id ?? scope.FirstOrDefault()?.Id;

        return new Actor(
            userId,
            user.OrganizationId,
            sessionId ?? Guid.Empty,
            user.FullName,
            user.Roles.ToHashSet(StringComparer.Ordinal),
            user.Roles.SelectMany(SystemRoles.PermissionsOf).ToHashSet(StringComparer.Ordinal),
            user.AllBranches,
            [.. scope.Select(b => new ActorBranch(b.Id, b.Code, b.Name, b.TimeZone, b.Id == defaultId))],
            user.MustChangePassword)
        {
            OrganizationBranchIds = all.Select(b => b.Id).ToHashSet(),
        };
    }

    private async Task<UserRow?> FindUserAsync(Guid userId, Guid? sessionId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.FirstAsync("""
            SELECT u.organization_id, u.full_name, u.all_branches, u.must_change_password,
                   ARRAY(SELECT r.system_code::text FROM identity.user_roles ur JOIN identity.roles r ON r.id = ur.role_id
                         WHERE ur.user_id = u.id AND r.system_code IS NOT NULL) AS roles,
                   ARRAY(SELECT b.branch_id FROM identity.user_branches b WHERE b.user_id = u.id) AS branch_ids,
                   (SELECT b.branch_id FROM identity.user_branches b WHERE b.user_id = u.id AND b.is_default) AS default_branch
            FROM identity.users u
            WHERE u.id = @u AND (@s::uuid IS NULL OR EXISTS (SELECT 1 FROM identity.sessions s WHERE s.user_id = u.id AND s.id = @s AND s.revoked_at IS NULL)) AND u.status IN ('Active', 'Locked')
            """, r => new UserRow(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<Guid[]>(5), r.IsDBNull(6) ? null : r.GetGuid(6)),
            ("u", userId), ("s", sessionId));
    }
}
