using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;

namespace Pharmacy.IntegrationTests;

/// <summary>The shared part of all background exports, with a kind that only exists here: a CSV of numbers (US-09-19, US-10-05, US-03-16, US-07-16).</summary>
public sealed class FileExportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private sealed record Numbers(int Rows);

    private sealed class NumbersKind(Db db) : IFileExportKind
    {
        public Func<Task<Error?>> BeforeEnd { get; set; } = () => Task.FromResult<Error?>(null);

        public int Runs { get; private set; }

        public string Kind => "numbers";

        public TimeSpan Lifetime => TimeSpan.FromHours(24);

        public Error? Check(Actor actor, FileExport export) => ExportAccess.Require(actor, export.BranchId, "reports.export");

        public async Task<Result<ExportedFile>> WriteAsync(Actor actor, FileExport export, Stream output, CancellationToken cancellationToken)
        {
            Runs++;
            var rows = 0;
            await using var s = await db.OpenAsync(cancellationToken);
            await using (var csv = new CsvLines(output))
            {
                await csv.WriteAsync("الرقم", "text");
                await foreach (var number in s.StreamAsync("SELECT generate_series(1, @n)", r => r.GetInt32(0), ("n", export.Read<Numbers>().Rows)))
                {
                    await csv.WriteAsync(number, "=danger");
                    rows++;
                }
            }

            return await BeforeEnd() is { } error ? Result<ExportedFile>.Failure(error) : Result<ExportedFile>.Success(new ExportedFile("numbers.csv", "text/csv; charset=utf-8", rows));
        }

        public Task OnFinishedAsync(DbSession s, Actor actor, FileExport export)
            => s.AuditAsync(actor, "FINANCE.REPORT_EXPORTED", "FileExport", export.Id, after: new { export.Status, export.RowCount, export.FailureCode }, branchId: export.BranchId);

        public Task OnDownloadAsync(DbSession s, Actor actor, FileExport export)
            => s.AuditAsync(actor, "FINANCE.REPORT_EXPORTED", "FileExport", export.Id, after: new { outcome = "Downloaded" }, branchId: export.BranchId);
    }

    private WebApplicationFactory<Program> _host = null!;

    private NumbersKind Kind => _host.Services.GetServices<IFileExportKind>().OfType<NumbersKind>().Single();

    private FileExports Exports => _host.Services.GetRequiredService<FileExports>();

    public Task InitializeAsync()
    {
        _host = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IFileExportKind, NumbersKind>()));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        await _host.DisposeAsync();
    }

    private async Task<Actor> ActorAsync(TestUser user) => (await _host.Services.GetRequiredService<IActorLoader>().LoadAsync(user.Id, CancellationToken.None))! with { CorrelationId = "the-request" };

    private async Task<Result<FileExportView>> RequestAsync(TestUser user, int rows = 3, IdempotentRequest? key = null)
    {
        var actor = await ActorAsync(user);
        var db = _host.Services.GetRequiredService<Db>();
        Task<Result<FileExportView>> Queue(DbSession s) => Exports.RequestAsync(s, actor, "numbers", pharmacy.BranchId, new Numbers(rows));
        return key is null ? await db.TransactAsync(Queue) : await db.TransactOnceAsync(key, Queue);
    }

    private Task RunAsync() => _host.Services.GetServices<IBackgroundJob>().OfType<FileExportJob>().Single().RunAsync(CancellationToken.None);

    private async Task<HttpResponseMessage> SendAsync(TestUser user, string path)
    {
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u LIMIT 1", ("u", user.Id));
        using var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", _host.Services.GetRequiredService<TokenService>().CreateAccessToken(user.Id, pharmacy.OrganizationId, session));
        return await client.GetAsync(new Uri("/api/v1/exports" + path, UriKind.Relative));
    }

    private async Task<ApiResponse> GetAsync(TestUser user, string path)
    {
        using var response = await SendAsync(user, path);
        return await TestUser.ReadAsync(response);
    }

    private async Task<string> StatusAsync(TestUser user, Guid id)
    {
        var state = await GetAsync(user, $"/{id}");
        return state["status"].GetString() + (state["failureCode"].GetString() is { } code ? " " + code : "");
    }

    private IEnumerable<string> Files() => !Directory.Exists(pharmacy.Factory.FilesPath) ? [] : Directory.EnumerateFiles(pharmacy.Factory.FilesPath, "*", SearchOption.AllDirectories);

    private Task<long> NotificationsAsync(TestUser user, string type) => pharmacy.ScalarAsync<long>(
        "SELECT count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id WHERE r.user_id = @u AND n.type = @t", ("u", user.Id), ("t", type));

    [Fact] // the shared part of US-09-19-AC1, US-10-05-AC1 (120,000 rows with a byte order mark), AC2 and US-07-16-AC1, AC4
    public async Task A_large_file_is_made_in_the_background_for_its_requester_only()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var id = (await RequestAsync(manager, 120_000)).Value!.Id;
        (await StatusAsync(manager, id)).Should().Be("Queued");
        (await GetAsync(manager, $"/{id}/file")).Code.Should().Be("EXPORTS.NOT_READY");

        await RunAsync();

        var state = await GetAsync(manager, $"/{id}");
        (state["status"].GetString(), state["rowCount"].GetInt64(), state["fileName"].GetString()).Should().Be(("Completed", 120_000L, "numbers.csv"));
        (state["expiresAt"].GetDateTimeOffset() - state["completedAt"].GetDateTimeOffset()).Should().Be(TimeSpan.FromHours(24));
        state.Text.Should().NotContain("parameters").And.NotContain("fileId");
        using (var file = await SendAsync(manager, $"/{id}/file"))
        {
            var bytes = await file.Content.ReadAsByteArrayAsync();
            bytes[..3].Should().Equal(0xEF, 0xBB, 0xBF);
            bytes.Should().HaveCount((int)state["sizeBytes"].GetInt64());
            var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n");
            lines.Should().HaveCount(120_002, "a header, the rows and the end of the last line");
            (lines[0], lines[1], lines[120_000]).Should().Be(("الرقم,text", "1,'=danger", "120000,'=danger"));
            file.Content.Headers.ContentDisposition!.FileName.Should().Be("numbers.csv");
            file.Headers.CacheControl!.NoStore.Should().BeTrue();
        }

        foreach (var path in new[] { $"/{id}", $"/{id}/file" })
        {
            var other = await GetAsync(pharmacy.Owner, path);
            (other.Status, other.Code).Should().Be((404, "COMMON.NOT_FOUND"), "it belongs to its requester, not even to the owner");
        }

        (await GetAsync(pharmacy.Owner, "")).Items().Should().BeEmpty();
        (await GetAsync(manager, "")).Items().Should().ContainSingle();
        (await NotificationsAsync(manager, "EXPORT_READY")).Should().Be(1);
        (await NotificationsAsync(pharmacy.Owner, "EXPORT_READY")).Should().Be(0);
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(after_json::text || correlation_id, ' ' ORDER BY id) FROM platform.audit_logs WHERE entity_id = @e AND correlation_id = 'the-request'", ("e", id)))
            .Should().Be("""{"status": "Completed", "rowCount": 120000, "failureCode": null}the-request""");
        (await pharmacy.AuditCountAsync("FINANCE.REPORT_EXPORTED", id)).Should().Be(2, "the file was made and downloaded once");
    }

    [Fact] // SPEC-09 §11 rule 4: the permissions of the moment count, when the file is made and when it is downloaded
    public async Task A_permission_that_was_taken_away_stops_the_file()
    {
        var (first, second) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Manager));
        var done = (await RequestAsync(first)).Value!.Id;
        await RunAsync();
        var waiting = (await RequestAsync(second)).Value!.Id;

        await pharmacy.ExecuteAsync("DELETE FROM identity.user_branches WHERE user_id = @u", ("u", second.Id));
        await RunAsync();
        (await GetAsync(second, $"/{waiting}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await pharmacy.ScalarAsync<string>("SELECT status || ' ' || failure_code FROM platform.file_exports WHERE id = @id", ("id", waiting))).Should().Be("Failed EXPORTS.PERMISSION_REVOKED");
        (await NotificationsAsync(second, "EXPORT_FAILED")).Should().Be(1);

        await pharmacy.ExecuteAsync("UPDATE identity.user_roles SET role_id = @r WHERE user_id = @u", ("r", await pharmacy.RoleIdAsync("CASHIER")), ("u", first.Id));
        (await GetAsync(first, $"/{done}/file")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await GetAsync(first, "")).Items().Should().BeEmpty();
        (await RequestAsync(first)).Error!.Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        var gone = await pharmacy.UserAsync(SystemRoles.Manager);
        var orphan = (await RequestAsync(gone)).Value!.Id;
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", gone.Id));
        await RunAsync();
        (await pharmacy.ScalarAsync<string>("SELECT failure_code FROM platform.file_exports WHERE id = @id", ("id", orphan))).Should().Be("EXPORTS.PERMISSION_REVOKED");
    }

    [Fact]
    public async Task An_error_is_tried_again_three_times_and_leaves_no_file()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var before = Files().Count();
        Kind.BeforeEnd = () => throw new IOException("The disk is full.");
        var id = (await RequestAsync(manager)).Value!.Id;
        foreach (var state in new[] { "Queued", "Queued", "Failed EXPORTS.GENERATION_FAILED" })
        {
            await FluentActions.Awaiting(RunAsync).Should().ThrowAsync<AggregateException>("the run of the job is recorded as failed");
            (await StatusAsync(manager, id)).Should().Be(state);
            Files().Should().HaveCount(before);
        }

        (await GetAsync(manager, $"/{id}/file")).Code.Should().Be("EXPORTS.FAILED");
        (await NotificationsAsync(manager, "EXPORT_FAILED")).Should().Be(1);
        await RunAsync();
        Kind.Runs.Should().Be(3);

        Kind.BeforeEnd = () => Task.FromResult<Error?>(new Error("REPORTS.EXPORT_ROW_LIMIT_EXCEEDED", "Too many rows.", ErrorKind.Unprocessable));
        var refused = (await RequestAsync(manager)).Value!.Id;
        await RunAsync();
        (await StatusAsync(manager, refused)).Should().Be("Failed REPORTS.EXPORT_ROW_LIMIT_EXCEEDED", "a refusal is not tried again");
        Files().Should().HaveCount(before);
    }

    [Fact]
    public async Task After_a_restart_a_file_that_was_cut_off_is_made_again()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var id = (await RequestAsync(manager)).Value!.Id;
        using var stop = new CancellationTokenSource();
        Kind.BeforeEnd = async () =>
        {
            await stop.CancelAsync(); // the server stops while the file is written
            stop.Token.ThrowIfCancellationRequested();
            return null;
        };
        await FluentActions.Awaiting(() => _host.Services.GetServices<IBackgroundJob>().OfType<FileExportJob>().Single().RunAsync(stop.Token)).Should().ThrowAsync<OperationCanceledException>();
        (await StatusAsync(manager, id)).Should().Be("Running");
        var half = await pharmacy.ScalarAsync<Guid>("SELECT file_id FROM platform.file_exports WHERE id = @id", ("id", id));
        Files().Should().Contain(f => f.EndsWith(half.ToString("N"), StringComparison.Ordinal));

        Kind.BeforeEnd = () => Task.FromResult<Error?>(null);
        await RunAsync();

        (await StatusAsync(manager, id)).Should().Be("Completed");
        Files().Should().NotContain(f => f.EndsWith(half.ToString("N"), StringComparison.Ordinal));
        (await SendAsync(manager, $"/{id}/file")).StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
    }

    [Fact]
    public async Task Two_runs_at_once_make_a_file_once()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        await RequestAsync(manager);
        Kind.BeforeEnd = async () =>
        {
            await Task.Delay(200);
            return null;
        };

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RunAsync()));

        Kind.Runs.Should().Be(1);
        (await NotificationsAsync(manager, "EXPORT_READY")).Should().Be(1);
    }

    [Fact] // SAC-09-06, BR-09-016, US-07-16-AC4
    public async Task A_file_is_deleted_after_its_time()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var id = (await RequestAsync(manager)).Value!.Id;
        await RunAsync();
        var file = (await pharmacy.ScalarAsync<Guid>("SELECT file_id FROM platform.file_exports WHERE id = @id", ("id", id))).ToString("N");
        Files().Should().Contain(f => f.EndsWith(file, StringComparison.Ordinal));

        pharmacy.Factory.Clock.Now = DateTimeOffset.UtcNow.AddHours(24).AddMinutes(1);
        // The token of the request has expired by then too, so the service is asked directly.
        (await Exports.OpenAsync(await ActorAsync(manager), id, CancellationToken.None)).Error.Should().Match<Error>(e => e.Code == "EXPORTS.EXPIRED" && e.Kind == ErrorKind.Gone, "also before the job deletes it");
        (await Exports.GetAsync(await ActorAsync(manager), id, CancellationToken.None)).Value!.Status.Should().Be("Expired");
        await RunAsync();
        Files().Should().NotContain(f => f.EndsWith(file, StringComparison.Ordinal));
        pharmacy.Factory.Clock.Now = null;
        (await GetAsync(manager, $"/{id}/file")).Status.Should().Be(410);

        pharmacy.Factory.Clock.Now = DateTimeOffset.UtcNow.AddDays(31);
        await RunAsync();
        pharmacy.Factory.Clock.Now = null;
        (await GetAsync(manager, $"/{id}")).Status.Should().Be(404, "the row is kept for 30 days");
    }

    [Fact] // FR-09-045, and US-07-16-AC5: the same key gives the same export
    public async Task A_user_has_at_most_three_unfinished_files()
    {
        var (manager, other) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Manager));
        var key = new IdempotentRequest(pharmacy.OrganizationId, manager.Id, Guid.NewGuid(), "POST test", [1]);
        var first = await RequestAsync(manager, key: key);
        (await RequestAsync(manager, key: key)).Value!.Id.Should().Be(first.Value!.Id);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RequestAsync(manager)));

        answers.Count(a => a.IsSuccess).Should().Be(2);
        answers.Where(a => !a.IsSuccess).Should().OnlyContain(a => a.Error!.Code == "EXPORTS.TOO_MANY" && a.Error.Kind == ErrorKind.TooManyRequests);
        (await RequestAsync(other)).IsSuccess.Should().BeTrue();
        await RunAsync();
        (await RequestAsync(manager)).IsSuccess.Should().BeTrue();
    }
}
