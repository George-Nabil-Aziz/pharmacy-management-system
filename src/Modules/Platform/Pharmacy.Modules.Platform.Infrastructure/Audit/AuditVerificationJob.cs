using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <summary>
/// Makes the checks that somebody asked for, and by itself one every night after 02:30 and a full one every Sunday after 03:30, both in
/// Cairo time. A night when the server was off is made up for at the next start.
/// </summary>
public sealed class AuditVerificationJob(Db db, AuditVerification verification, TimeProvider clock) : IBackgroundJob
{
    private static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
    private static readonly TimeSpan Nightly = new(2, 30, 0);
    private static readonly TimeSpan Weekly = new(3, 30, 0);

    private sealed record Chain(Guid OrganizationId, DateTimeOffset? LastRun, DateTimeOffset? LastFullRun);

    public string Name => "platform.audit-verification";

    public TimeSpan Interval => TimeSpan.FromSeconds(10); // every tick, because somebody may be waiting for the answer

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await RunRequestedAsync(cancellationToken);

        List<Chain> chains;
        await using (var s = await db.OpenAsync(cancellationToken))
        {
            chains = await s.QueryAsync("""
                SELECT c.organization_id, max(v.started_at), max(v.started_at) FILTER (WHERE v.is_full)
                FROM (SELECT organization_id FROM platform.audit_chain_heads UNION SELECT organization_id FROM platform.audit_logs WHERE sealed_at IS NULL) c
                LEFT JOIN platform.audit_chain_verifications v ON v.organization_id = c.organization_id AND v.trigger = 'Scheduled'
                GROUP BY c.organization_id
                """, r => new Chain(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateTimeOffset>(2)));
        }

        var now = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Cairo).DateTime;
        var (night, week) = (Latest(now, now.Date + Nightly, days: 1), Latest(now, now.Date.AddDays(-(int)now.DayOfWeek) + Weekly, days: 7));
        foreach (var chain in chains)
        {
            var full = chain.LastFullRun is null || chain.LastFullRun < week;
            if (full || chain.LastRun < night)
            {
                await verification.StartAsync(chain.OrganizationId, "Scheduled", full, null, cancellationToken); // a requested one that came in meanwhile goes first
            }
        }

        await RunRequestedAsync(cancellationToken);
    }

    /// <summary>The planned time, or the one before it when it is still to come.</summary>
    private static DateTimeOffset Latest(DateTime now, DateTime planned, int days)
    {
        var last = planned > now ? planned.AddDays(-days) : planned;
        return new DateTimeOffset(last, Cairo.GetUtcOffset(last));
    }

    private async Task RunRequestedAsync(CancellationToken cancellationToken)
    {
        foreach (var running in await verification.RunningAsync(cancellationToken))
        {
            await verification.ExecuteAsync(running, cancellationToken);
        }
    }
}
