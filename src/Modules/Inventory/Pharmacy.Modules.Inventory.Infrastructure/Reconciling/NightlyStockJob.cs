using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reconciling;

/// <summary>Values the stock of the day that ended (US-04-26) and reconciles balances with the ledger (US-04-18), once a night after 01:30 branch time.</summary>
public sealed class NightlyStockJob(StockBranches branches, Reconciliation reconciliation, Valuation valuation) : IBackgroundJob
{
    private static readonly TimeOnly Start = new(1, 30);

    public string Name => "inventory.nightly";

    public TimeSpan Interval => TimeSpan.FromMinutes(30);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var due = (await branches.ActiveAsync(cancellationToken)).Where(b => b.LocalTime >= Start).Select(b => b.Context).ToList();
        foreach (var context in due)
        {
            await valuation.TakeSnapshotsAsync(context, cancellationToken);
        }

        foreach (var first in due.GroupBy(c => c.OrganizationId).Select(g => g.First()))
        {
            if (!await reconciliation.HasNightlyRunAsync(first.OrganizationId, first.BusinessDate, cancellationToken))
            {
                await reconciliation.RunAsync(first.OrganizationId, null, cancellationToken);
            }
        }
    }
}
