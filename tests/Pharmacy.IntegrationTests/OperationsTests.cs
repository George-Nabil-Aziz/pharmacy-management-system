using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Operations;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-24: health of the server, its background jobs, its backups and the proofs that they can be restored.</summary>
public sealed class OperationsTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Url = "/api/v1/platform";
    private const string Broken = "platform.notification-purge"; // any job that the application has

    private IServiceProvider Services => pharmacy.Factory.Services;

    public Task InitializeAsync() => pharmacy.ExecuteAsync("""
        DELETE FROM platform.job_runs; DELETE FROM platform.job_failures; DELETE FROM platform.backup_runs; DELETE FROM platform.restore_drills;
        DELETE FROM platform.notification_recipients; DELETE FROM platform.notifications;
        """);

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(int Status, string Text)> AnonymousAsync(string url)
    {
        using var client = pharmacy.Client();
        using var response = await client.GetAsync(url);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Dictionary<string, string?> Statuses(ApiResponse health) => health["dependencies"].EnumerateArray().ToDictionary(d => d.GetProperty("name").GetString()!, d => d.GetProperty("status").GetString());

    private sealed class TestJob(string name, TimeSpan interval) : IBackgroundJob
    {
        public bool Fails { get; set; }

        public int Runs { get; private set; }

        public string Name => name;

        public TimeSpan Interval => interval;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Runs++;
            return Fails ? throw new InvalidOperationException("The disk is full; password=hunter2") : Task.CompletedTask;
        }
    }

    /// <summary>What the server does every 30 seconds, with this job and the one that raises the alarm.</summary>
    private Task TickAsync(params IBackgroundJob[] jobs) => new JobScheduler([.. jobs, Services.GetServices<IBackgroundJob>().Single(j => j.Name == "platform.job-alerts")],
        new PostgresJobRunStore(pharmacy.ConnectionString), Services.GetRequiredService<TimeProvider>(), NullLogger<JobScheduler>.Instance).RunDueJobsAsync();

    private async Task<JsonElement> JobAsync(string name) => (await pharmacy.Owner.GetAsync(Url + "/jobs"))["items"].EnumerateArray().Single(j => j.GetProperty("name").GetString() == name);

    private Task<long> AlarmsAsync() => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id WHERE n.type = 'BACKGROUND_JOB_FAILING' AND r.user_id = @u", ("u", pharmacy.OwnerId));

    [Fact] // US-10-24-AC1, TS-10-114, FR-10-052
    public async Task Health_says_what_works_and_the_public_answer_is_one_word()
    {
        (await AnonymousAsync("/health/live")).Should().Be((200, "Healthy"));
        (await AnonymousAsync("/health/ready")).Should().Be((200, "Degraded"), "no job has run yet");
        await TickAsync();
        (await AnonymousAsync("/health/ready")).Should().Be((200, "Healthy"));

        var health = await pharmacy.Owner.GetAsync(Url + "/health");
        health["status"].GetString().Should().Be("Healthy");
        health["version"].GetString().Should().NotBeNullOrEmpty();
        Statuses(health).Should().BeEquivalentTo(new Dictionary<string, string?> { ["database"] = "Healthy", ["files"] = "Healthy", ["jobs"] = "Healthy", ["malwareScanner"] = "NotConfigured" });
        health["dependencies"][0].GetProperty("version").GetString().Should().MatchRegex(@"^\d+");
        health["dependencies"].EnumerateArray().Should().OnlyContain(d => d.GetProperty("latencyMs").GetInt32() >= 0);

        await pharmacy.ExecuteAsync("UPDATE platform.job_runs SET last_started_at = now() - interval '16 minutes', last_finished_at = now() - interval '16 minutes'");
        Statuses(await pharmacy.Owner.GetAsync(Url + "/health"))["jobs"].Should().Be("Degraded");
    }

    private sealed class NoStorage(bool hangs) : IFileStorage
    {
        public Task<Guid> SaveAsync(Stream content, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> SaveAsync(Guid id, Func<Stream, Task> write, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task CheckAsync(CancellationToken cancellationToken = default) => hangs ? Task.Delay(Timeout.Infinite, CancellationToken.None) : throw new IOException("There is not enough space on the disk.");
    }

    [Fact] // US-10-24-AC1, SPEC-10 §18: each dependency down; NFR-10-013: at most two seconds each
    public async Task Health_without_a_dependency()
    {
        await TickAsync();
        var clock = Services.GetRequiredService<TimeProvider>();
        var (db, files, scanner) = (Services.GetRequiredService<Db>(), Services.GetRequiredService<IFileStorage>(), Services.GetRequiredService<IMalwareScanner>());
        async Task<string> Status(PlatformHealth health) => (await health.CheckAsync(CancellationToken.None)).Status;

        (await Status(new PlatformHealth(new Db("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x;Timeout=30"), files, scanner, clock))).Should().Be("Unhealthy");
        (await Status(new PlatformHealth(db, new NoStorage(hangs: false), scanner, clock))).Should().Be("Unhealthy");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (await Status(new PlatformHealth(db, new NoStorage(hangs: true), scanner, clock))).Should().Be("Unhealthy");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "it gives up after two");
        (await Status(new PlatformHealth(db, files, new ClamAvScanner(new ClamAvOptions { Host = "127.0.0.1", Port = 1 }), clock))).Should().Be("Degraded", "selling goes on without the scanner");
    }

    [Fact] // US-10-24-AC1, FR-10-053, SPEC-10 §18
    public async Task A_job_that_fails_three_times_in_a_row_alarms_the_owners_once()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var (job, good) = (new TestJob(Broken, TimeSpan.Zero) { Fails = true }, new TestJob("prescriptions.expiry", TimeSpan.FromMinutes(30)));

        await TickAsync(job, good);
        await TickAsync(job, good);
        (await AlarmsAsync()).Should().Be(0);
        await TickAsync(job, good);
        await TickAsync(job, good);
        (await AlarmsAsync()).Should().Be(1, "three failures alarm, the fourth does not repeat it");
        var told = (await pharmacy.Owner.GetAsync("/api/v1/notifications"))["items"].EnumerateArray().Single();
        (told.GetProperty("severity").GetString(), told.GetProperty("parameters").GetProperty("jobName").GetString(), told.GetProperty("parameters").GetProperty("failureCount").GetInt32()).Should().Be(("Critical", Broken, 3));
        (await manager.GetAsync("/api/v1/notifications"))["items"].GetArrayLength().Should().Be(0);

        var state = await JobAsync(Broken);
        (state.GetProperty("lastStatus").GetString(), state.GetProperty("consecutiveFailures").GetInt32(), state.GetProperty("failuresLast24Hours").GetInt32(), state.GetProperty("canRetry").GetBoolean()).Should().Be(("Failed", 4, 4, true));
        state.GetProperty("lastFailure").GetProperty("error").GetString().Should().Contain("The disk is full").And.NotContain("hunter2");
        var healthy = await JobAsync("prescriptions.expiry");
        (healthy.GetProperty("lastStatus").GetString(), healthy.GetProperty("intervalSeconds").GetInt32(), healthy.GetProperty("failuresLast24Hours").GetInt32(), good.Runs).Should().Be(("Succeeded", 1800, 0, 1));
        healthy.GetProperty("nextRunAt").GetDateTimeOffset().Should().BeCloseTo(healthy.GetProperty("lastStartedAt").GetDateTimeOffset().AddMinutes(30), TimeSpan.FromSeconds(1));
        (await JobAsync("identity.sign-in-cleanup")).GetProperty("lastStatus").ValueKind.Should().Be(JsonValueKind.Null, "it has not run yet");

        // It works again, and breaks again later: a new alarm.
        job.Fails = false;
        await TickAsync(job);
        (await JobAsync(Broken)).GetProperty("consecutiveFailures").GetInt32().Should().Be(0);
        job.Fails = true;
        for (var i = 0; i < 3; i++) await TickAsync(job);
        (await AlarmsAsync()).Should().Be(2);
    }

    [Fact] // US-10-24-AC1, FR-10-053: the last failed run can be repeated before the interval has passed
    public async Task A_failed_job_can_be_started_again()
    {
        var job = new TestJob(Broken, TimeSpan.FromDays(1)) { Fails = true };
        await TickAsync(job);
        await TickAsync(job);
        job.Runs.Should().Be(1, "it is not due before tomorrow");
        var run = (await JobAsync(Broken)).GetProperty("lastFailure").GetProperty("id").GetGuid();

        (await pharmacy.Owner.PostAsync($"{Url}/jobs/runs/{run}/retry")).Status.Should().Be(202);
        (await JobAsync(Broken)).GetProperty("retryRequested").GetBoolean().Should().BeTrue();
        (await pharmacy.Owner.PostAsync($"{Url}/jobs/runs/{run}/retry")).Code.Should().Be("SETTINGS.JOB_NOT_FAILED", "once is enough");
        job.Fails = false;
        await TickAsync(job);
        await TickAsync(job);
        job.Runs.Should().Be(2);
        (await pharmacy.AuditCountAsync("SETTINGS.JOB_RETRY_REQUESTED", run)).Should().Be(1);

        // Asked for while the clock was ahead: once, and not at every tick until that day.
        await pharmacy.ExecuteAsync("UPDATE platform.job_runs SET retry_requested_at = now() + interval '3 years' WHERE name = @n", ("n", Broken));
        await TickAsync(job);
        await TickAsync(job);
        job.Runs.Should().Be(3);

        // US-10-24-AC2, TS-10-115
        (await pharmacy.Owner.PostAsync($"{Url}/jobs/runs/{run}/retry")).Code.Should().Be("SETTINGS.JOB_NOT_FAILED");
        (await pharmacy.Owner.PostAsync($"{Url}/jobs/runs/{Guid.NewGuid()}/retry")).Status.Should().Be(404);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.job_runs WHERE retry_requested_at IS NOT NULL")).Should().Be(0);
    }

    private Task BackupAsync(string age, string status = "Succeeded", int every = 10)
        => pharmacy.ExecuteAsync("""
            INSERT INTO platform.backup_runs (started_at, finished_at, status, label, size_bytes, every_minutes, problem)
            SELECT now() - @age::interval, now() - @age::interval, @s, CASE WHEN @s = 'Succeeded' THEN 'pharmacy-20261229-101500' END, CASE WHEN @s = 'Succeeded' THEN 5242880 END, @every, CASE WHEN @s = 'Failed' THEN 'No space left on device' END
            """, ("age", age), ("s", status), ("every", every));

    [Fact] // US-10-24-AC1, FR-10-054, SPEC-10 §18
    public async Task The_state_of_the_backups_and_when_they_are_too_old()
    {
        async Task<ApiResponse> Status() => await pharmacy.Owner.GetAsync(Url + "/backups");
        var none = await Status();
        (none["isOverdue"].GetBoolean(), none["lastSuccessful"].ValueKind, none["isDrillOverdue"].GetBoolean()).Should().Be((true, JsonValueKind.Null, true));

        await BackupAsync("30 hours", every: 1440);
        (await Status())["isOverdue"].GetBoolean().Should().BeTrue("26 hours are the limit, however rarely backups are planned");
        await BackupAsync("25 hours", every: 1440);
        (await Status())["isOverdue"].GetBoolean().Should().BeFalse();
        await BackupAsync("26 minutes");
        (await Status())["isOverdue"].GetBoolean().Should().BeTrue("one is made every 10 minutes");
        await BackupAsync("24 minutes");
        await BackupAsync("4 minutes", "Failed");
        var status = await Status();
        status["isOverdue"].GetBoolean().Should().BeFalse("the last good one counts");
        (status["lastSuccessful"].GetProperty("label").GetString(), status["lastSuccessful"].GetProperty("sizeBytes").GetInt64(), status["everyMinutes"].GetInt32()).Should().Be(("pharmacy-20261229-101500", 5242880, 10));
        status["latestRuns"].EnumerateArray().Select(r => r.GetProperty("status").GetString()).Should().Equal("Failed", "Succeeded", "Succeeded", "Succeeded", "Succeeded");
        status["latestRuns"][0].GetProperty("problem").GetString().Should().Be("No space left on device");

        // No archive of the write-ahead log on this server, and nothing pretends that there is one.
        var archiving = await pharmacy.ScalarAsync<string>("SHOW archive_mode") != "off";
        (status["wal"].GetProperty("isArchiving").GetBoolean(), status["wal"].GetProperty("isLate").GetBoolean() && !archiving).Should().Be((archiving, false));
        if (!archiving) status["wal"].GetProperty("lagSeconds").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static object Drill(int daysAgo = 1, string result = "Passed", object? minutes = null, string target = "Old laptop", int backupDaysAgo = 2, string? notes = null)
        => new { performedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo), backupUsedAt = DateTimeOffset.UtcNow.AddDays(-backupDaysAgo), targetEnvironment = target, measuredRtoMinutes = minutes ?? 45, result, notes };

    [Fact] // US-10-24-AC1, FR-10-054
    public async Task A_restore_drill_is_recorded_and_counts_for_35_days_when_it_passed()
    {
        async Task<bool> Overdue() => (await pharmacy.Owner.GetAsync(Url + "/backups"))["isDrillOverdue"].GetBoolean();
        (await pharmacy.Owner.PostAsync(Url + "/restore-drills", Drill(36, backupDaysAgo: 37))).Status.Should().Be(201);
        (await pharmacy.Owner.PostAsync(Url + "/restore-drills", Drill(1, "Failed", notes: "The disk was too small"))).Status.Should().Be(201);
        (await Overdue()).Should().BeTrue("the good one is too old, and the new one failed");

        var passed = await pharmacy.Owner.PostAsync(Url + "/restore-drills", Drill(34, backupDaysAgo: 35));
        passed.Status.Should().Be(201, passed.Text);
        (await Overdue()).Should().BeFalse();
        (await pharmacy.AuditCountAsync("SETTINGS.RESTORE_DRILL_RECORDED", passed.Id)).Should().Be(1);

        var list = await pharmacy.Owner.GetAsync(Url + "/restore-drills");
        list["totalCount"].GetInt32().Should().Be(3);
        list["items"].EnumerateArray().Select(d => d.GetProperty("result").GetString()).Should().Equal("Failed", "Passed", "Passed");
        list["items"][0].GetProperty("notes").GetString().Should().Be("The disk was too small");
        list["items"][0].GetProperty("performedBy").GetGuid().Should().Be(pharmacy.OwnerId);
    }

    [Fact] // US-10-24-AC2, TS-10-115, VR-10-026
    public async Task Wrong_drills_are_refused_and_leave_nothing()
    {
        foreach (var (body, field) in new (object, string)[]
        {
            (Drill(-1), "performedAt"), (Drill(3, backupDaysAgo: 2), "backupUsedAt"), (Drill(minutes: -1), "measuredRtoMinutes"), (Drill(result: "Maybe"), "result"), (Drill(target: " "), "targetEnvironment"),
            (Drill(target: new string('x', 101)), "targetEnvironment"), (Drill(notes: new string('x', 1001)), "notes"), (new { }, "performedAt"),
        })
        {
            var refused = await pharmacy.Owner.PostAsync(Url + "/restore-drills", body);
            (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"), refused.Text);
            refused["errors"].EnumerateObject().Select(e => e.Name).Should().Contain(field);
        }

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.restore_drills")).Should().Be(0);
    }

    [Fact] // US-10-24-AC3, TS-10-116: owners only (SPEC-10 §5.2)
    public async Task Only_owners_see_and_manage_the_server()
    {
        foreach (var role in SystemRoles.All.Select(r => r.Code))
        {
            (SystemRoles.PermissionsOf(role).Contains("settings.operations.read"), SystemRoles.PermissionsOf(role).Contains("settings.operations.manage")).Should().Be((role == SystemRoles.Owner, role == SystemRoles.Owner), role);
        }

        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        foreach (var path in new[] { "/health", "/jobs", "/backups", "/restore-drills" })
        {
            (await manager.GetAsync(Url + path)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        }

        var reader = await pharmacy.CustomUserAsync("settings.operations.read");
        (await reader.GetAsync(Url + "/jobs")).Status.Should().Be(200);
        (await reader.PostAsync(Url + "/restore-drills", Drill())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await reader.PostAsync($"{Url}/jobs/runs/{Guid.NewGuid()}/retry")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }
}

/// <summary>US-10-24 with a second pharmacy in the same database.</summary>
public sealed class OperationsOfTwoPharmaciesTests(TwoPharmacies two) : IClassFixture<TwoPharmacies>
{
    [Fact] // US-10-24-AC4, TS-10-117
    public async Task A_restore_drill_is_shown_to_its_own_pharmacy_only()
    {
        var now = DateTimeOffset.UtcNow;
        (await two.Pharmacy.Owner.PostAsync("/api/v1/platform/restore-drills", new { performedAt = now.AddDays(-1), backupUsedAt = now.AddDays(-1), targetEnvironment = "Old laptop", measuredRtoMinutes = 45, result = "Passed" })).Status.Should().Be(201);

        (await two.Pharmacy.Owner.GetAsync("/api/v1/platform/restore-drills"))["totalCount"].GetInt32().Should().Be(1);
        (await two.Outsider.GetAsync("/api/v1/platform/restore-drills"))["totalCount"].GetInt32().Should().Be(0);
        (await two.Outsider.GetAsync("/api/v1/platform/backups"))["isDrillOverdue"].GetBoolean().Should().BeTrue();
    }
}
