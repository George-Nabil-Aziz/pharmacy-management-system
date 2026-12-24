using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <summary>Reads what a stock operation needs about its branch. Uses its own connections, so it runs before the transaction.</summary>
public sealed class StockContexts(IBranchDirectory branches, ISettingsReader settings, TimeProvider clock)
{
    public async Task<StockContext> CreateAsync(Guid organizationId, Guid branchId, Guid userId, string correlationId, CancellationToken ct)
    {
        var branch = (await branches.ListAsync(organizationId, ct)).Single(b => b.Id == branchId);
        var window = await settings.GetAsync(PharmacySettings.DoNotSellWindowDays, organizationId, branchId, ct);
        var at = clock.GetUtcNow();
        var businessDate = new BusinessCalendar(clock).BusinessDateOf(at, branch.TimeZone);
        return new StockContext(organizationId, branchId, branch.Code, userId, correlationId, at, businessDate, businessDate.AddDays(window));
    }

    public Task<StockContext> CreateAsync(Actor actor, Guid branchId, CancellationToken ct)
        => CreateAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
}
