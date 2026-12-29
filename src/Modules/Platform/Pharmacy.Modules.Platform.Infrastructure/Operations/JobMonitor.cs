using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.BuildingBlocks.Web.Logging;

namespace Pharmacy.Modules.Platform.Infrastructure.Operations;

public sealed record JobFailure(Guid Id, DateTimeOffset StartedAt, string Error);

/// <param name="IntervalSeconds">0 to 30: at every look of the server at its jobs, which is every 30 seconds.</param>
/// <param name="NextRunAt">Null for a job that has not run yet: it runs at the next look.</param>
/// <param name="LastFailure">Of the last 30 days. It can be started again while it is the last run.</param>
public sealed record JobState(
    string Name, int IntervalSeconds, string? LastStatus, DateTimeOffset? LastStartedAt, int? LastDurationMs, DateTimeOffset? NextRunAt, int FailuresLast24Hours, int ConsecutiveFailures, bool RetryRequested, JobFailure? LastFailure)
{
    public string Id => Name;

    public bool CanRetry => LastStatus == "Failed" && !RetryRequested;
}

/// <summary>The background jobs of the server and how they went (US-10-24, FR-10-053). They belong to the server, not to one organization.</summary>
public sealed class JobMonitor(Db db, IEnumerable<IBackgroundJob> jobs, TimeProvider clock)
{
    private const int LongestError = 500;

    private static readonly Error NotFound = new("COMMON.NOT_FOUND", "The run was not found.", ErrorKind.NotFound);
    private static readonly Error NotFailed = new("SETTINGS.JOB_NOT_FAILED", "The job has run since. Reload the page.", ErrorKind.Conflict);

    public async Task<IReadOnlyList<JobState>> ListAsync(CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        var rows = (await s.QueryAsync("""
            SELECT r.name, r.last_status, r.last_started_at, r.last_finished_at, r.consecutive_failures, r.retry_requested_at IS NOT NULL AS retry, f.id AS failure_id, f.started_at AS failed_at, f.error,
                   (SELECT count(*) FROM platform.job_failures c WHERE c.name = r.name AND c.started_at > @day)::integer AS failures
            FROM platform.job_runs r LEFT JOIN LATERAL (SELECT * FROM platform.job_failures l WHERE l.name = r.name ORDER BY l.started_at DESC, l.id DESC LIMIT 1) f ON true
            """, r => (Name: r.Get<string>("name")!, Map: (Func<TimeSpan, JobState>)Map(r)), ("day", clock.GetUtcNow().AddDays(-1)))).ToDictionary(r => r.Name, r => r.Map, StringComparer.Ordinal);
        return [.. jobs.OrderBy(j => j.Name, StringComparer.Ordinal).Select(j => rows.TryGetValue(j.Name, out var map) ? map(j.Interval) : new JobState(j.Name, (int)j.Interval.TotalSeconds, null, null, null, null, 0, 0, false, null))];
    }

    /// <summary>Lets the job run at the next look of the server, within 30 seconds. The jobs still run one after the other.</summary>
    public Task<Result> RetryAsync(Actor actor, Guid runId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return db.TransactAsync(async s =>
        {
            var name = await s.ScalarAsync<string>("SELECT name FROM platform.job_failures WHERE id = @id", ("id", runId));
            if (name is null || jobs.All(j => j.Name != name))
            {
                return Result.Failure(NotFound);
            }

            // Only the last run of the job, and only once.
            if (await s.ExecuteAsync("""
                UPDATE platform.job_runs r SET retry_requested_at = @now FROM platform.job_failures f
                WHERE f.id = @id AND r.name = f.name AND r.last_started_at = f.started_at AND r.last_status = 'Failed' AND r.retry_requested_at IS NULL
                """, ("now", clock.GetUtcNow()), ("id", runId)) == 0)
            {
                return Result.Failure(NotFailed);
            }

            await s.AuditAsync(actor, "SETTINGS.JOB_RETRY_REQUESTED", "BackgroundJob", runId, after: new { job = name });
            return Result.Success();
        }, cancellationToken);
    }

    private static Func<TimeSpan, JobState> Map(NpgsqlDataReader r)
    {
        var (name, status, started, finished) = (r.Get<string>("name")!, r.Get<string>("last_status"), r.Get<DateTimeOffset>("last_started_at"), r.Get<DateTimeOffset>("last_finished_at"));
        var (failures, consecutive, retry) = (r.Get<int>("failures"), r.Get<int>("consecutive_failures"), r.Get<bool>("retry"));
        var failure = r.Get<Guid?>("failure_id") is { } id ? new JobFailure(id, r.Get<DateTimeOffset>("failed_at"), Shown(r.Get<string>("error")!)) : null;
        return interval => new JobState(name, (int)interval.TotalSeconds, status, started, (int)Math.Clamp((finished - started).TotalMilliseconds, 0, int.MaxValue), started + interval, failures, consecutive, retry, failure);
    }

    private static string Shown(string error)
    {
        var text = LogRedactor.Redact(error);
        return text.Length <= LongestError ? text : text[..LongestError] + "…";
    }
}
