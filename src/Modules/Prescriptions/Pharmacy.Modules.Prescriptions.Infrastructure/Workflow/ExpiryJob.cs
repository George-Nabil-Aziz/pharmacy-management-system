using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <summary>
/// Marks prescriptions as expired after their last valid day (US-08-11). It runs all day, so every branch is handled soon
/// after its own midnight; a run without due prescriptions changes nothing. Dispensing must not rely on it: it checks the
/// date itself (FR-08-028).
/// </summary>
public sealed partial class ExpiryJob(Db db, IBranchDirectory branches, TimeProvider clock, ILogger<ExpiryJob> logger) : IBackgroundJob
{
    private const int BatchSize = 1000;

    public string Name => "prescriptions.expiry";

    public TimeSpan Interval => TimeSpan.FromMinutes(30);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var calendar = new BusinessCalendar(clock);
        var expired = 0;
        foreach (var organizationId in await OrganizationsAsync(cancellationToken))
        {
            foreach (var branch in await branches.ListAsync(organizationId, cancellationToken))
            {
                expired += await ExpireAsync(organizationId, branch.Id, calendar.BusinessDateNow(branch.TimeZone), cancellationToken);
            }
        }

        if (expired > 0)
        {
            LogExpired(expired);
        }
    }

    /// <summary>The organizations that have an open prescription.</summary>
    private async Task<List<Guid>> OrganizationsAsync(CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("SELECT DISTINCT organization_id FROM prescriptions.prescriptions WHERE status IN ('Draft', 'PendingVerification', 'Verified', 'PartiallyDispensed')", r => r.GetGuid(0));
    }

    private async Task<int> ExpireAsync(Guid organizationId, Guid branchId, DateOnly today, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        var total = 0;
        int batch;
        do
        {
            // One statement, so one transaction per batch. A prescription that somebody is changing is left for the next run.
            batch = await s.ExecuteAsync("""
                WITH due AS (
                    SELECT id, status FROM prescriptions.prescriptions
                    WHERE organization_id = @o AND branch_id = @b AND expires_on < @today AND status IN ('Draft', 'PendingVerification', 'Verified', 'PartiallyDispensed')
                    ORDER BY expires_on LIMIT @size FOR NO KEY UPDATE SKIP LOCKED),
                expired AS (
                    UPDATE prescriptions.prescriptions p SET status = 'Expired', updated_at = @now, updated_by = NULL FROM due WHERE p.id = due.id)
                INSERT INTO prescriptions.prescription_status_history (id, organization_id, branch_id, prescription_id, from_status, to_status, changed_at, reason)
                SELECT gen_random_uuid(), @o, @b, id, status, 'Expired', @now, 'Validity ended' FROM due
                """, ("o", organizationId), ("b", branchId), ("today", today), ("size", BatchSize), ("now", clock.GetUtcNow()));
            total += batch;
        }
        while (batch == BatchSize);

        return total;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} prescriptions expired")]
    private partial void LogExpired(int count);
}
