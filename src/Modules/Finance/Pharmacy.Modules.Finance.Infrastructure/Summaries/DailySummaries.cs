using System.Text;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Finance.Domain;

namespace Pharmacy.Modules.Finance.Infrastructure.Summaries;

/// <param name="Metric">A figure of the summary, or a rule that does not hold, such as <c>RC-03</c>.</param>
public sealed record SummaryDifference(DateOnly BusinessDate, string Metric, decimal Stored, decimal Calculated, DateTimeOffset FoundAt);

/// <param name="ChangedDays">How many days had other figures than stored; null until it is completed.</param>
public sealed record SummaryRebuild(Guid Id, DateOnly From, DateOnly To, string Status, int? ChangedDays, DateTimeOffset RequestedAt, string RequestedByName, DateTimeOffset? CompletedAt);

/// <param name="UpdatedUntil">Null before the first run of the job.</param>
/// <param name="Differences">The newest 50 that the nightly check found.</param>
/// <param name="Rebuild">The last one that was asked for.</param>
public sealed record SummaryState(DateTimeOffset? UpdatedUntil, DateOnly? LastNightCheck, IReadOnlyList<SummaryDifference> Differences, SummaryRebuild? Rebuild);

public sealed record RebuildRequest(DateOnly? From, DateOnly? To);

/// <summary>
/// The stored figures of each business date (US-09-02). They are a copy: <see cref="DailyFiguresReader"/> calculates them from the documents
/// with the queries of the reports. Whoever reads them gets the days that changed since the last update freshly calculated, so they never
/// differ from the reports.
/// </summary>
public sealed class DailySummaries(Db db, DailyFiguresReader reader, IDomainEventPublisher events, TimeProvider clock)
{
    /// <summary>A document gets its time before its transaction is committed. No transaction takes this long.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10);

    private const int ChunkDays = 31;
    private const int NightDays = 7; // FR-09-008

    private static readonly Error InProgress = new("REPORTS.PROJECTION_REBUILD_IN_PROGRESS", "The figures of this branch are being calculated already.", ErrorKind.Conflict);

    private static readonly string[] Columns = [.. DailyFigures.Metrics.Select(m => SnakeCase(m.ToString()))];
    private static readonly string Upsert = $"""
        INSERT INTO finance.daily_branch_summaries AS d (organization_id, branch_id, business_date, {string.Join(", ", Columns)}, last_recomputed_at) VALUES (@o, @b, @date, {string.Join(", ", Columns.Select(c => "@" + c))}, @now)
        ON CONFLICT (organization_id, branch_id, business_date) DO UPDATE SET {string.Join(", ", Columns.Select(c => $"{c} = EXCLUDED.{c}"))}, version = d.version + 1, last_recomputed_at = @now
        WHERE ({string.Join(", ", Columns.Select(c => "d." + c))}) IS DISTINCT FROM ({string.Join(", ", Columns.Select(c => "EXCLUDED." + c))})
        """;

    /// <summary>The figures of every date with activity in the period.</summary>
    public async Task<IReadOnlyDictionary<DateOnly, DailyFigures>> ReadAsync(FiguresBranch branch, DateOnly from, DateOnly to, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(branch);
        // First the progress and the stored rows, then what changed since: a day that is updated in between is only calculated once more.
        Dictionary<DateOnly, DailyFigures> days;
        DateTimeOffset? until;
        await using (var s = await db.OpenAsync(ct))
        {
            until = await UpdatedUntilAsync(s, branch);
            days = until is null ? [] : await StoredAsync(s, branch, from, to);
        }

        if (until is null)
        {
            return (await reader.CalculateAsync(branch, from, to, ct)).ToDictionary(d => d.Key, d => d.Value.Figures);
        }

        foreach (var (start, end) in ReportPeriod.Covering((await reader.ChangedAsync(branch, Since(until.Value), ct)).Where(d => d >= from && d <= to), ChunkDays))
        {
            foreach (var (date, day) in await reader.CalculateAsync(branch, start, end, ct))
            {
                days[date] = day.Figures;
            }
        }

        return days;
    }

    /// <summary>Calculates the days again whose documents changed since the last time. The first time that is every day. The caller holds the lock of the branch.</summary>
    internal async Task UpdateAsync(FiguresBranch branch, CancellationToken ct)
    {
        var started = clock.GetUtcNow();
        DateTimeOffset? until;
        await using (var s = await db.OpenAsync(ct))
        {
            until = await UpdatedUntilAsync(s, branch);
        }

        var changed = await reader.ChangedAsync(branch, until is null ? DateTimeOffset.UnixEpoch : Since(until.Value), ct);
        foreach (var (from, to) in ReportPeriod.Covering(changed, ChunkDays))
        {
            await StoreAsync(branch, from, to, changed.Contains, ct);
        }

        await using var session = await db.OpenAsync(ct);
        await session.ExecuteAsync("""
            INSERT INTO finance.daily_summary_progress (organization_id, branch_id, updated_until) VALUES (@o, @b, @t) ON CONFLICT (organization_id, branch_id) DO UPDATE SET updated_until = @t
            """, ("o", branch.OrganizationId), ("b", branch.BranchId), ("t", started));
    }

    /// <summary>Compares the last seven days with the documents, corrects what differs and tells the owners (FR-09-008). Once a night.</summary>
    internal async Task CheckNightAsync(FiguresBranch branch, DateOnly today, CancellationToken ct)
    {
        await using (var s = await db.OpenAsync(ct))
        {
            if (await s.ScalarAsync<bool>("SELECT last_night_check >= @today FROM finance.daily_summary_progress WHERE organization_id = @o AND branch_id = @b", ("today", today), ("o", branch.OrganizationId), ("b", branch.BranchId)))
            {
                return;
            }
        }

        var (from, to, now) = (today.AddDays(-NightDays), today.AddDays(-1), clock.GetUtcNow());
        var calculated = await reader.CalculateAsync(branch, from, to, ct);
        await db.TransactAsync(async s =>
        {
            var stored = await StoredAsync(s, branch, from, to);
            var differences = new List<SummaryDifference>();
            foreach (var date in stored.Keys.Union(calculated.Keys).Order())
            {
                var (before, day) = (stored.GetValueOrDefault(date, DailyFigures.Empty), calculated.GetValueOrDefault(date) ?? new CalculatedDay(DailyFigures.Empty, 0));
                var after = day.Figures;
                differences.AddRange(after.DifferencesTo(before).Select(m => new SummaryDifference(date, CamelCase(m.ToString()), before[m], after[m], now)));
                if (after.NetSales + after.NetTaxCollected != after.CashFlowFromSales) differences.Add(new(date, "RC-03", after.CashFlowFromSales, after.NetSales + after.NetTaxCollected, now));
                if (day.LedgerCogs != after.Cogs) differences.Add(new(date, "RC-05", day.LedgerCogs, after.Cogs, now));
                await WriteAsync(s, branch, date, after, now);
            }

            foreach (var d in differences)
            {
                await s.ExecuteAsync("INSERT INTO finance.daily_summary_differences (id, organization_id, branch_id, business_date, metric, stored, calculated, found_at) VALUES (@id, @o, @b, @date, @metric, @stored, @calculated, @now)",
                    ("id", Guid.CreateVersion7()), ("o", branch.OrganizationId), ("b", branch.BranchId), ("date", d.BusinessDate), ("metric", d.Metric), ("stored", d.Stored), ("calculated", d.Calculated), ("now", now));
            }

            if (differences.Count > 0)
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, branch.OrganizationId, branch.BranchId, NotificationType.FiguresDriftDetected,
                    new Dictionary<string, object?> { ["dayCount"] = differences.Select(d => d.BusinessDate).Distinct().Count(), ["businessDate"] = differences.Max(d => d.BusinessDate) }, "DailySummary", branch.BranchId), s.Ct);
            }

            await s.ExecuteAsync("UPDATE finance.daily_summary_progress SET last_night_check = @today WHERE organization_id = @o AND branch_id = @b", ("today", today), ("o", branch.OrganizationId), ("b", branch.BranchId));
            return Result.Success();
        }, ct);
    }

    /// <summary>Asks for a new calculation of a period (FR-09-010); the job does it.</summary>
    public async Task<Result<SummaryRebuild>> RequestRebuildAsync(Actor actor, Guid branchId, RebuildRequest input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        if (input.From is not { } from || input.To is not { } to || from > to || to > today || new ReportPeriod(from, to).Days > ReportPeriod.MaxDays)
        {
            return Result<SummaryRebuild>.Failure(Errors.Validation(("from", "REPORTS.REBUILD_RANGE_INVALID")));
        }

        try
        {
            return await db.TransactOnceAsync(request, async s =>
            {
                var rebuild = new SummaryRebuild(Guid.CreateVersion7(), from, to, "Queued", null, clock.GetUtcNow(), actor.FullName, null);
                await s.ExecuteAsync("""
                    INSERT INTO finance.daily_summary_rebuilds (id, organization_id, branch_id, from_date, to_date, requested_at, requested_by, requested_by_name) VALUES (@id, @o, @b, @from, @to, @now, @u, @name)
                    """, ("id", rebuild.Id), ("o", actor.OrganizationId), ("b", branchId), ("from", from), ("to", to), ("now", rebuild.RequestedAt), ("u", actor.UserId), ("name", actor.FullName));
                await s.AuditAsync(actor, "FINANCE.DAILY_SUMMARY_REBUILT", "DailySummary", rebuild.Id, after: new { from, to }, branchId: branchId);
                return Result<SummaryRebuild>.Success(rebuild);
            }, ct);
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_daily_summary_rebuilds_open")
        {
            return Result<SummaryRebuild>.Failure(InProgress);
        }
    }

    /// <summary>Runs what was asked for. One that a restart cut off is <c>Running</c> and is done again: it gives the same rows.</summary>
    internal async Task RebuildAsync(FiguresBranch branch, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        (string, object?)[] key = [("o", branch.OrganizationId), ("b", branch.BranchId)];
        var open = await s.FirstAsync("""
            UPDATE finance.daily_summary_rebuilds SET status = 'Running' WHERE organization_id = @o AND branch_id = @b AND status IN ('Queued', 'Running') RETURNING id, from_date, to_date
            """, r => Tuple.Create(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2)), key);
        if (open is null)
        {
            return;
        }

        var changed = 0;
        try
        {
            for (var from = open.Item2; from <= open.Item3; from = from.AddDays(ChunkDays))
            {
                var to = from.AddDays(ChunkDays - 1);
                changed += await StoreAsync(branch, from, to < open.Item3 ? to : open.Item3, _ => true, ct);
            }
        }
        catch when (!ct.IsCancellationRequested) // the user sees it and may ask again; the job records the error
        {
            await s.ExecuteAsync("UPDATE finance.daily_summary_rebuilds SET status = 'Failed', completed_at = @now WHERE organization_id = @o AND branch_id = @b AND id = @id", [.. key, ("id", open.Item1), ("now", clock.GetUtcNow())]);
            throw;
        }

        await s.ExecuteAsync("UPDATE finance.daily_summary_rebuilds SET status = 'Completed', changed_days = @changed, completed_at = @now WHERE organization_id = @o AND branch_id = @b AND id = @id",
            [.. key, ("id", open.Item1), ("changed", changed), ("now", clock.GetUtcNow())]);
    }

    public async Task<SummaryState> StateAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        (string, object?)[] key = [("o", actor.OrganizationId), ("b", branchId)];
        var progress = await s.FirstAsync("SELECT updated_until, last_night_check FROM finance.daily_summary_progress WHERE organization_id = @o AND branch_id = @b",
            r => Tuple.Create(r.GetFieldValue<DateTimeOffset>(0), r.IsDBNull(1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(1)), key);
        return new SummaryState(progress?.Item1, progress?.Item2,
            await s.QueryAsync("SELECT business_date, metric, stored, calculated, found_at FROM finance.daily_summary_differences WHERE organization_id = @o AND branch_id = @b ORDER BY found_at DESC, business_date DESC, id LIMIT 50",
                r => new SummaryDifference(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetDecimal(2), r.GetDecimal(3), r.GetFieldValue<DateTimeOffset>(4)), key),
            await s.FirstAsync("SELECT id, from_date, to_date, status, changed_days, requested_at, requested_by_name, completed_at FROM finance.daily_summary_rebuilds WHERE organization_id = @o AND branch_id = @b ORDER BY requested_at DESC, id DESC LIMIT 1",
                r => new SummaryRebuild(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.GetFieldValue<DateTimeOffset>(5), r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7)), key));
    }

    /// <summary>Calculates a period and writes the days that differ. Stored days that have no document any more become zero.</summary>
    /// <param name="wanted">Other days of the period stay as they are, so that the nightly check finds what is wrong with them.</param>
    /// <returns>How many days changed.</returns>
    private async Task<int> StoreAsync(FiguresBranch branch, DateOnly from, DateOnly to, Func<DateOnly, bool> wanted, CancellationToken ct)
    {
        var (days, now, changed) = (await reader.CalculateAsync(branch, from, to, ct), clock.GetUtcNow(), 0);
        await db.TransactAsync(async s =>
        {
            changed = 0; // after a deadlock all of this runs again
            foreach (var date in (await StoredAsync(s, branch, from, to)).Keys.Union(days.Keys).Where(wanted).Order())
            {
                changed += await WriteAsync(s, branch, date, days.GetValueOrDefault(date)?.Figures ?? DailyFigures.Empty, now);
            }

            return Result.Success();
        }, ct);
        return changed;
    }

    private static Task<int> WriteAsync(DbSession s, FiguresBranch branch, DateOnly date, DailyFigures figures, DateTimeOffset now)
        => s.ExecuteAsync(Upsert, [("o", branch.OrganizationId), ("b", branch.BranchId), ("date", date), ("now", now), .. DailyFigures.Metrics.Select((m, i) => (Columns[i], (object?)figures[m]))]);

    private static async Task<Dictionary<DateOnly, DailyFigures>> StoredAsync(DbSession s, FiguresBranch branch, DateOnly from, DateOnly to)
        => (await s.QueryAsync($"SELECT business_date, {string.Join(", ", Columns.Select(c => c + "::numeric"))} FROM finance.daily_branch_summaries WHERE organization_id = @o AND branch_id = @b AND business_date BETWEEN @from AND @to",
            r => (Date: r.GetFieldValue<DateOnly>(0), Figures: new DailyFigures(m => r.GetFieldValue<decimal>(1 + (int)m))), ("o", branch.OrganizationId), ("b", branch.BranchId), ("from", from), ("to", to))).ToDictionary(d => d.Date, d => d.Figures);

    private static Task<DateTimeOffset?> UpdatedUntilAsync(DbSession s, FiguresBranch branch)
        => s.ScalarAsync<DateTimeOffset?>("SELECT updated_until FROM finance.daily_summary_progress WHERE organization_id = @o AND branch_id = @b", ("o", branch.OrganizationId), ("b", branch.BranchId));

    /// <summary>A time in the future comes from a clock that was wrong then.</summary>
    private DateTimeOffset Since(DateTimeOffset until) => (until < clock.GetUtcNow() ? until : clock.GetUtcNow()) - Overlap;

    private static string SnakeCase(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name)
        {
            text.Append(char.IsUpper(c) && text.Length > 0 ? "_" : "").Append(char.ToLowerInvariant(c));
        }

        return text.ToString();
    }

    internal static string CamelCase(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
