using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Summaries;

/// <summary>
/// Keeps the daily summaries of every branch up to date: changed days within a minute (NFR-09-003), a check of the last week once a night
/// after 02:00 branch time, and the calculations that somebody asked for. One branch that fails does not stop the others.
/// </summary>
public sealed class DailySummaryJob(Db db, DailySummaries summaries, IOrganizationDirectory organizations, IBranchDirectory branches, TimeProvider clock) : IBackgroundJob
{
    private static readonly TimeOnly NightCheck = new(2, 0);

    public string Name => "finance.daily-summary";

    public TimeSpan Interval => TimeSpan.Zero; // every tick of the job host

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        foreach (var organizationId in await organizations.ListIdsAsync(cancellationToken))
        {
            foreach (var branch in await branches.ListAsync(organizationId, cancellationToken)) // also inactive ones: their past stays in the reports
            {
                try
                {
                    await RunAsync(new FiguresBranch(organizationId, branch.Id, branch.TimeZone), cancellationToken);
                }
#pragma warning disable CA1031 // Recorded with the run of the job below.
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
                {
                    failures.Add(ex);
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The daily summary of a branch could not be updated.", failures);
        }
    }

    private async Task RunAsync(FiguresBranch branch, CancellationToken ct)
    {
        await using var alone = await DatabaseLock.TryAsync(db, $"daily-summary:{branch.BranchId}", ct);
        if (alone is null)
        {
            return;
        }

        await summaries.UpdateAsync(branch, ct);
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZone)).DateTime;
        if (TimeOnly.FromDateTime(local) >= NightCheck)
        {
            await summaries.CheckNightAsync(branch, DateOnly.FromDateTime(local), ct);
        }

        await summaries.RebuildAsync(branch, ct);
    }
}
