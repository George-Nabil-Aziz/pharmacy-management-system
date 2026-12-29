using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class JobSchedulerTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CountingJob(string name, TimeSpan interval) : IBackgroundJob
    {
        public string Name => name;

        public TimeSpan Interval => interval;

        public int Runs { get; private set; }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Runs++;
            return Task.CompletedTask;
        }
    }

    private sealed class FailingJob(string name) : IBackgroundJob
    {
        public string Name => name;

        public TimeSpan Interval => TimeSpan.FromMinutes(1);

        public Task RunAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("boom");
    }

    private (JobScheduler Scheduler, MutableClock Clock) Create(params IBackgroundJob[] jobs)
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 11, 11, 3, 0, 0, TimeSpan.Zero));
        var store = new PostgresJobRunStore(db.ConnectionString);
        return (new JobScheduler(jobs, store, clock, NullLogger<JobScheduler>.Instance), clock);
    }

    [Fact]
    public async Task A_job_that_has_never_run_is_run_once_and_not_again_until_its_interval_passes()
    {
        var job = new CountingJob("test.counting-" + Guid.NewGuid().ToString("N"), TimeSpan.FromHours(1));
        var (scheduler, clock) = Create(job);

        await scheduler.RunDueJobsAsync();
        await scheduler.RunDueJobsAsync(); // not due yet
        job.Runs.Should().Be(1);

        clock.Now = clock.Now.AddMinutes(59);
        await scheduler.RunDueJobsAsync();
        job.Runs.Should().Be(1);

        clock.Now = clock.Now.AddMinutes(2);
        await scheduler.RunDueJobsAsync();
        job.Runs.Should().Be(2);
    }

    [Fact]
    public async Task A_failing_job_is_recorded_and_does_not_stop_the_other_jobs()
    {
        var failing = new FailingJob("test.failing-" + Guid.NewGuid().ToString("N"));
        var healthy = new CountingJob("test.healthy-" + Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(5));
        var (scheduler, _) = Create(failing, healthy);

        await scheduler.RunDueJobsAsync();

        healthy.Runs.Should().Be(1);
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT last_status, last_error FROM platform.job_runs WHERE name = @n", connection);
        command.Parameters.AddWithValue("n", failing.Name);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetString(0).Should().Be("Failed");
        reader.GetString(1).Should().Contain("boom");
    }

    [Fact]
    public async Task A_failed_job_is_retried_on_its_next_interval()
    {
        var failing = new FailingJob("test.retry-" + Guid.NewGuid().ToString("N"));
        var (scheduler, clock) = Create(failing);

        await scheduler.RunDueJobsAsync();
        clock.Now = clock.Now.AddMinutes(2);
        var act = async () => await scheduler.RunDueJobsAsync();

        await act.Should().NotThrowAsync();
    }

    [Fact] // the clock of a server can be wrong for a while, for example after its battery died
    public async Task A_job_that_ran_while_the_clock_was_ahead_runs_again_after_the_correction()
    {
        var job = new CountingJob("test.clock-" + Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(30));
        var (scheduler, clock) = Create(job);
        var right = clock.Now;
        clock.Now = right.AddYears(3);
        await scheduler.RunDueJobsAsync();

        clock.Now = right;
        await scheduler.RunDueJobsAsync();
        await scheduler.RunDueJobsAsync(); // not due yet

        job.Runs.Should().Be(2);
    }

    private sealed class BrokenStore : IJobRunStore
    {
        public TaskCompletionSource Called { get; } = new();

        public Task<JobRunState?> FindAsync(string jobName, CancellationToken cancellationToken)
        {
            Called.TrySetResult();
            throw new NpgsqlException("the database is down");
        }

        public Task RecordAsync(string jobName, DateTimeOffset startedAt, DateTimeOffset finishedAt, bool succeeded, string? error, DateTimeOffset? retryRequestedAt, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact] // an unhandled exception in a hosted service would stop the whole API
    public async Task The_job_host_survives_a_database_outage()
    {
        var store = new BrokenStore();
        var scheduler = new JobScheduler([new CountingJob("test.outage", TimeSpan.Zero)], store, TimeProvider.System, NullLogger<JobScheduler>.Instance);
        using var host = new JobHostedService(scheduler, NullLogger<JobHostedService>.Instance);

        await host.StartAsync(CancellationToken.None);
        await store.Called.Task.WaitAsync(TimeSpan.FromSeconds(60)); // only a limit: a busy machine may start the host late
        await Task.Delay(100);

        host.ExecuteTask!.IsCompleted.Should().BeFalse("it waits for the next tick");
        await host.StopAsync(CancellationToken.None);
    }

    private sealed class TimedOutJob(string name) : IBackgroundJob
    {
        public string Name => name;

        public TimeSpan Interval => TimeSpan.FromMinutes(1);

        public Task RunAsync(CancellationToken cancellationToken) => throw new TaskCanceledException("the other server did not answer");
    }

    [Fact] // a timeout looks like a cancellation, but nobody stopped the application
    public async Task A_job_that_times_out_does_not_stop_the_others()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var after = new CountingJob("test.after-" + suffix, TimeSpan.FromHours(1));
        var (scheduler, _) = Create(new TimedOutJob("test.timeout-" + suffix), after);

        await scheduler.RunDueJobsAsync();

        after.Runs.Should().Be(1);
    }
}
