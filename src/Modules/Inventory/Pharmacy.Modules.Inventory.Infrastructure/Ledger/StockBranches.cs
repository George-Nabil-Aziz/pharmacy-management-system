using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <param name="LocalTime">The time on the wall of the branch.</param>
public sealed record StockBranch(StockContext Context, TimeOnly LocalTime);

/// <summary>The branches the background jobs work on.</summary>
public sealed class StockBranches(Db db, IBranchDirectory branches, StockContexts contexts)
{
    /// <summary>Every active branch of the organizations that have stock. Movements and records of jobs have no user, so the user id is empty.</summary>
    public async Task<IReadOnlyList<StockBranch>> ActiveAsync(CancellationToken ct)
    {
        List<Guid> organizations;
        await using (var s = await db.OpenAsync(ct))
        {
            organizations = await s.QueryAsync("SELECT DISTINCT organization_id FROM inventory.batches UNION SELECT DISTINCT organization_id FROM inventory.reorder_settings", r => r.GetGuid(0));
        }

        var active = new List<StockBranch>();
        foreach (var organizationId in organizations)
        {
            foreach (var branch in (await branches.ListAsync(organizationId, ct)).Where(b => b.IsActive))
            {
                var context = await contexts.CreateAsync(organizationId, branch.Id, Guid.Empty, "job", ct);
                active.Add(new StockBranch(context, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(context.At, TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZone)).DateTime)));
            }
        }

        return active;
    }
}
