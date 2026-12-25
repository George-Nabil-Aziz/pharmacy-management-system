using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Every organization keeps at least one active Owner (BR-01-007).</summary>
internal static class Owners
{
    public static readonly Error LastOwner = new("IDENTITY.LAST_OWNER", "The pharmacy must keep at least one active owner.", ErrorKind.Conflict);

    /// <summary>
    /// Lets one change that can remove an Owner run at a time, by locking the OWNER role row. Without it two owners who
    /// remove each other at the same moment would both succeed. Call it before anything else in the transaction.
    /// </summary>
    public static Task LockAsync(DbSession s, Guid organizationId)
        => s.ExecuteAsync("SELECT 1 FROM identity.roles WHERE organization_id = @o AND system_code = 'OWNER' FOR NO KEY UPDATE", ("o", organizationId));

    public static Task<bool> IsOwnerAsync(DbSession s, Guid userId)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM identity.user_roles ur JOIN identity.roles r ON r.id = ur.role_id WHERE ur.user_id = @u AND r.system_code = 'OWNER')", ("u", userId));

    public static Task<bool> AnotherIsActiveAsync(DbSession s, Guid organizationId, Guid userId, DateTime now)
        => s.ScalarAsync<bool>($"""
            SELECT EXISTS (SELECT 1 FROM identity.users u JOIN identity.user_roles ur ON ur.user_id = u.id JOIN identity.roles r ON r.id = ur.role_id
                           WHERE u.organization_id = @o AND u.id <> @u AND r.system_code = 'OWNER' AND {UserAccess.EffectiveStatus} = 'Active')
            """, ("o", organizationId), ("u", userId), ("now", now));
}
