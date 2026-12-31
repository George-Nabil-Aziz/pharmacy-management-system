using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <summary>
/// Evaluates each business date after it has ended in every branch, an hour later so that nothing of it is still being written. Days on which
/// the server was off are made up for, up to a month of them; the first run starts with yesterday.
/// </summary>
public sealed class SuspiciousActivityJob(Db db, SuspiciousActivityEvaluator evaluator, IOrganizationDirectory organizations, IBranchDirectory branches, TimeProvider clock) : IBackgroundJob
{
    private const int MostDays = 31;
    private static readonly TimeSpan Delay = TimeSpan.FromHours(1);

    public string Name => "platform.suspicious-activity";

    public TimeSpan Interval => TimeSpan.FromMinutes(15);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var organizationId in await organizations.ListIdsAsync(cancellationToken))
        {
            await using var alone = await DatabaseLock.TryAsync(db, $"suspicious-activity:{organizationId}", cancellationToken);
            if (alone is null || await branches.ListAsync(organizationId, cancellationToken) is not { Count: > 0 } all)
            {
                continue;
            }

            var last = all.Min(b => SuspiciousActivity.DateOf(clock.GetUtcNow() - Delay, TimeZoneInfo.FindSystemTimeZoneById(b.TimeZone))).AddDays(-1);
            DateOnly? done;
            await using (var s = await db.OpenAsync(cancellationToken))
            {
                done = await s.ScalarAsync<DateOnly?>("SELECT max(business_date) FROM platform.suspicious_activity_runs WHERE organization_id = @o", ("o", organizationId));
            }

            var next = done?.AddDays(1) ?? last;
            for (var date = next < last.AddDays(1 - MostDays) ? last.AddDays(1 - MostDays) : next; date <= last; date = date.AddDays(1))
            {
                await evaluator.EvaluateAsync(organizationId, date, cancellationToken);
            }
        }
    }
}
