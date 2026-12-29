using Microsoft.Extensions.Logging;

namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

/// <param name="RetryRequestedAt">Somebody wants it to run now, whatever its interval says.</param>
public sealed record JobRunState(DateTimeOffset LastStartedAt, DateTimeOffset? RetryRequestedAt);

/// <summary>Remembers when each job last started and how it ended.</summary>
public interface IJobRunStore
{
    /// <summary>Null for a job that has never run.</summary>
    Task<JobRunState?> FindAsync(string jobName, CancellationToken cancellationToken);

    /// <param name="retryRequestedAt">The request that this run answers. One that came in while it was running stays.</param>
    Task RecordAsync(string jobName, DateTimeOffset startedAt, DateTimeOffset finishedAt, bool succeeded, string? error, DateTimeOffset? retryRequestedAt, CancellationToken cancellationToken);
}

/// <summary>
/// Runs every job whose interval has elapsed, one after the other. A failing job is recorded and logged but never
/// stops the other jobs, and is tried again after its next interval.
/// </summary>
public sealed partial class JobScheduler(IEnumerable<IBackgroundJob> jobs, IJobRunStore store, TimeProvider clock, ILogger<JobScheduler> logger)
{
    public async Task RunDueJobsAsync(CancellationToken cancellationToken = default)
    {
        foreach (var job in jobs)
        {
            var now = clock.GetUtcNow();
            var state = await store.FindAsync(job.Name, cancellationToken);
            // A start in the future comes from a clock that was wrong then. Waiting for that moment would stop the job until then.
            if (state is { RetryRequestedAt: null } && state.LastStartedAt <= now && now - state.LastStartedAt < job.Interval)
            {
                continue;
            }

            string? error = null;
            try
            {
                await job.RunAsync(cancellationToken);
            }
#pragma warning disable CA1031 // A job failure must be recorded and must not stop the scheduler.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested) // a timeout inside a job is a cancellation too, but a failure of that job
#pragma warning restore CA1031
            {
                error = ex.Message;
                LogJobFailed(logger, ex, job.Name);
            }

            await store.RecordAsync(job.Name, now, clock.GetUtcNow(), error is null, error, state?.RetryRequestedAt, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Background job {JobName} failed")]
    private static partial void LogJobFailed(ILogger logger, Exception exception, string jobName);
}
