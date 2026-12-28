using System.Globalization;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.BuildingBlocks.Infrastructure.ActionLog;

/// <summary>Creates the partition of the next month in advance and drops months whose newest possible entry is older than 180 days (FR-10-016).</summary>
public sealed class ActionLogMaintenanceJob(Db db, TimeProvider clock) : IBackgroundJob
{
    private const string Prefix = "api_action_logs_";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(180);

    public string Name => "platform.action-log-maintenance";

    public TimeSpan Interval => TimeSpan.FromDays(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var s = await db.OpenAsync(cancellationToken);
        foreach (var moment in new[] { now, now.AddMonths(1) })
        {
            await s.ExecuteAsync("SELECT platform.ensure_action_log_month(@t)", ("t", moment));
        }

        var months = await s.QueryAsync("SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid WHERE i.inhparent = 'platform.api_action_logs'::regclass", r => r.GetString(0));
        foreach (var name in months.Where(m => MonthOf(m) is { } month && month.AddMonths(1) < now - Retention))
        {
            await s.ExecuteAsync($"DROP TABLE platform.{name}"); // the name matched the pattern of MonthOf, so it is no foreign text
        }
    }

    private static DateTime? MonthOf(string table)
        => table.StartsWith(Prefix, StringComparison.Ordinal) && DateTime.TryParseExact(table[Prefix.Length..], "yyyy_MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? month : null;
}
