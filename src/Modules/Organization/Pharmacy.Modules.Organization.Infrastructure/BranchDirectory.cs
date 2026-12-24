using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Organization.Infrastructure;

public sealed class BranchDirectory(Db db) : IBranchDirectory
{
    public async Task<IReadOnlyList<BranchInfo>> ListAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("SELECT id, code, name, time_zone, status FROM org.branches WHERE organization_id = @o ORDER BY code",
            r => new BranchInfo(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4) == "Active"), ("o", organizationId));
    }
}
