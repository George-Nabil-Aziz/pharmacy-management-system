using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Organization.Infrastructure;

public sealed class OrganizationDirectory(Db db) : IOrganizationDirectory
{
    public async Task<string?> GetNameAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.ScalarAsync<string>("SELECT name FROM org.organizations WHERE id = @o", ("o", organizationId));
    }
}
