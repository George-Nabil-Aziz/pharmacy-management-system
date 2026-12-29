using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Platform.Infrastructure.Operations;

/// <param name="Label">Name of the backup, without its place.</param>
/// <param name="Problem">Why it failed, or what is wrong although the backup is complete.</param>
public sealed record BackupRun(Guid Id, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Status, string? Label, long? SizeBytes, string? Problem);

/// <param name="IsArchiving">False: there is no archive of the changes between two backups, so a restore goes back to a backup and not to any moment.</param>
/// <param name="LagSeconds">Since the last archived part; null without an archive.</param>
public sealed record WalArchive(bool IsArchiving, int? LagSeconds, bool IsLate);

/// <param name="EveryMinutes">How often the server makes one; null before the first report.</param>
/// <param name="IsOverdue">The last good backup is too old, or there is none.</param>
public sealed record BackupStatus(BackupRun? LastSuccessful, IReadOnlyList<BackupRun> LatestRuns, int? EveryMinutes, bool IsOverdue, WalArchive Wal, DateTimeOffset? LastPassedDrillAt, bool IsDrillOverdue);

public sealed record RestoreDrill(Guid Id, DateTimeOffset PerformedAt, Guid PerformedBy, DateTimeOffset BackupUsedAt, string TargetEnvironment, int MeasuredRtoMinutes, string Result, string? Notes);

/// <param name="MeasuredRtoMinutes">From the decision to restore until somebody could work with the restored data.</param>
public sealed record RestoreDrillInput(DateTimeOffset? PerformedAt, DateTimeOffset? BackupUsedAt, string? TargetEnvironment, int? MeasuredRtoMinutes, string? Result, string? Notes);

/// <summary>
/// The backups that <c>scripts/server/backup.ps1</c> wrote into <c>platform.backup_runs</c>, and the proofs that one can be restored
/// (US-10-24, FR-10-054). Backups belong to the server; a proof belongs to the organization whose user recorded it.
/// </summary>
public sealed class BackupMonitor(Db db, TimeProvider clock)
{
    private static readonly TimeSpan OldestBackup = TimeSpan.FromHours(26);
    private static readonly TimeSpan LongestWalLag = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DrillEvery = TimeSpan.FromDays(35);

    public async Task<BackupStatus> StatusAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = clock.GetUtcNow();
        await using var s = await db.OpenAsync(cancellationToken);
        var last = await s.FirstAsync("SELECT * FROM platform.backup_runs WHERE status = 'Succeeded' ORDER BY started_at DESC LIMIT 1", Map);
        var latest = await s.QueryAsync("SELECT * FROM platform.backup_runs ORDER BY started_at DESC, id LIMIT 10", Map);
        var every = await s.ScalarAsync<int?>("SELECT every_minutes FROM platform.backup_runs ORDER BY started_at DESC LIMIT 1");
        var drill = await s.ScalarAsync<DateTimeOffset?>("SELECT max(performed_at) FROM platform.restore_drills WHERE organization_id = @o AND result = 'Passed'", ("o", actor.OrganizationId));
        // The same rule as status.ps1, and never later than FR-10-054 asks for.
        var limit = every is { } minutes && TimeSpan.FromMinutes((2 * minutes) + 5) is var twice && twice < OldestBackup ? twice : OldestBackup;
        return new BackupStatus(last, latest, every, last is null || now - last.FinishedAt > limit, await WalAsync(s), drill, drill is null || now - drill > DrillEvery);
    }

    public async Task<Result<Page<RestoreDrill>>> DrillsAsync(Actor actor, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var paging = Paging.From(page, pageSize);
        if (!paging.IsSuccess)
        {
            return Result<Page<RestoreDrill>>.Failure(paging.Error!);
        }

        await using var s = await db.OpenAsync(cancellationToken);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM platform.restore_drills WHERE organization_id = @o", ("o", actor.OrganizationId));
        var rows = await s.QueryAsync("SELECT * FROM platform.restore_drills WHERE organization_id = @o ORDER BY performed_at DESC, id DESC LIMIT @size OFFSET @offset", r => new RestoreDrill(r.Get<Guid>("id"),
            r.Get<DateTimeOffset>("performed_at"), r.Get<Guid>("performed_by"), r.Get<DateTimeOffset>("backup_used_at"), r.Get<string>("target_environment")!, r.Get<int>("measured_rto_minutes"), r.Get<string>("result")!, r.Get<string>("notes")),
            ("o", actor.OrganizationId), ("size", paging.Value!.Size), ("offset", paging.Value.Offset));
        return Result<Page<RestoreDrill>>.Success(new Page<RestoreDrill>(rows, paging.Value.Number, paging.Value.Size, total));
    }

    public async Task<Result<RestoreDrill>> RecordDrillAsync(Actor actor, RestoreDrillInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var now = clock.GetUtcNow();
        var (target, notes) = (Clean(input.TargetEnvironment), Clean(input.Notes));
        var errors = new List<(string, string)>();
        if (input.PerformedAt is null) errors.Add(("performedAt", "COMMON.REQUIRED"));
        else if (input.PerformedAt > now) errors.Add(("performedAt", "SETTINGS.DRILL_IN_FUTURE"));
        if (input.BackupUsedAt is null) errors.Add(("backupUsedAt", "COMMON.REQUIRED"));
        else if (input.BackupUsedAt > (input.PerformedAt ?? now)) errors.Add(("backupUsedAt", "SETTINGS.DRILL_BACKUP_AFTER_DRILL"));
        if (target is null) errors.Add(("targetEnvironment", "COMMON.REQUIRED"));
        else if (target.Length > 100) errors.Add(("targetEnvironment", "COMMON.TOO_LONG"));
        if (input.MeasuredRtoMinutes is not (>= 0 and <= 100_000)) errors.Add(("measuredRtoMinutes", input.MeasuredRtoMinutes is null ? "COMMON.REQUIRED" : "COMMON.VALUE_INVALID"));
        if (input.Result is not ("Passed" or "Failed")) errors.Add(("result", input.Result is null ? "COMMON.REQUIRED" : "COMMON.VALUE_INVALID"));
        if (notes?.Length > 1000) errors.Add(("notes", "COMMON.TOO_LONG"));
        if (errors.Count > 0)
        {
            return Result<RestoreDrill>.Failure(Errors.Validation([.. errors]));
        }

        var drill = new RestoreDrill(Guid.CreateVersion7(), input.PerformedAt!.Value.ToUniversalTime(), actor.UserId, input.BackupUsedAt!.Value.ToUniversalTime(), target!, input.MeasuredRtoMinutes!.Value, input.Result!, notes);
        return await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("""
                INSERT INTO platform.restore_drills (id, organization_id, performed_at, performed_by, backup_used_at, target_environment, measured_rto_minutes, result, notes, recorded_at)
                VALUES (@id, @o, @at, @u, @backup, @target, @minutes, @result, @notes, @now)
                """, ("id", drill.Id), ("o", actor.OrganizationId), ("at", drill.PerformedAt), ("u", actor.UserId), ("backup", drill.BackupUsedAt), ("target", target), ("minutes", drill.MeasuredRtoMinutes),
                ("result", drill.Result), ("notes", notes), ("now", now));
            await s.AuditAsync(actor, "SETTINGS.RESTORE_DRILL_RECORDED", "RestoreDrill", drill.Id, after: new { drill.PerformedAt, drill.BackupUsedAt, drill.TargetEnvironment, drill.MeasuredRtoMinutes, drill.Result, drill.Notes });
            return Result<RestoreDrill>.Success(drill);
        }, cancellationToken);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Asks PostgreSQL itself, so an archive that somebody sets up later is seen without a change here.</summary>
    private static async Task<WalArchive> WalAsync(DbSession s)
    {
        if (await s.ScalarAsync<string>("SELECT current_setting('archive_mode')") is null or "off")
        {
            return new WalArchive(false, null, false);
        }

        var lag = await s.ScalarAsync<double?>("SELECT extract(epoch FROM now() - last_archived_time)::double precision FROM pg_stat_archiver");
        return new WalArchive(true, lag is null ? null : (int)Math.Clamp(lag.Value, 0, int.MaxValue), lag is null || lag > LongestWalLag.TotalSeconds);
    }

    private static BackupRun Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<DateTimeOffset>("started_at"), r.Get<DateTimeOffset>("finished_at"), r.Get<string>("status")!, r.Get<string>("label"), r.Get<long?>("size_bytes"), r.Get<string>("problem"));
}
