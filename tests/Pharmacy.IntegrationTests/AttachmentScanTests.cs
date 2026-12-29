using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;

namespace Pharmacy.IntegrationTests;

/// <summary>Malware scan of attachments (US-08-05-AC2, AC3, US-08-06-AC3, SPEC-08 §13 case 12) with a server that speaks the protocol of ClamAV.</summary>
public sealed class AttachmentScanTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private sealed class LaterClock(TimeSpan later) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + later;
    }

    /// <summary>The disk refuses to delete, for example because the file is still open.</summary>
    private sealed class StuckStorage(IFileStorage inner) : IFileStorage
    {
        public Task<Guid> SaveAsync(Stream content, CancellationToken cancellationToken = default) => inner.SaveAsync(content, cancellationToken);

        public Task<long> SaveAsync(Guid id, Func<Stream, Task> write, CancellationToken cancellationToken = default) => inner.SaveAsync(id, write, cancellationToken);

        public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken = default) => inner.OpenReadAsync(id, cancellationToken);

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new IOException("in use");

        public Task CheckAsync(CancellationToken cancellationToken = default) => inner.CheckAsync(cancellationToken);
    }

    private IServiceProvider Services => pharmacy.Factory.Services;

    private ClamAvOptions Options => Services.GetRequiredService<ClamAvOptions>();

    /// <summary>Each test starts without a scanner and without files that wait.</summary>
    public Task InitializeAsync()
    {
        (Options.Host, Options.TimeoutSeconds) = (null, 30);
        return pharmacy.ExecuteAsync("DELETE FROM prescriptions.prescription_attachments; DELETE FROM platform.notification_recipients; DELETE FROM platform.notifications");
    }

    public Task DisposeAsync() => InitializeAsync();

    private FakeClamd SwitchOn()
    {
        var clamd = new FakeClamd();
        Connect(clamd.Port);
        return clamd;
    }

    private void Connect(int port) => (Options.Host, Options.Port) = ("127.0.0.1", port);

    private Task RunJobAsync(TimeSpan later = default, IFileStorage? storage = null)
        => new AttachmentScanJob(Services.GetRequiredService<Db>(), storage ?? Services.GetRequiredService<IFileStorage>(), Services.GetRequiredService<IMalwareScanner>(),
            Services.GetRequiredService<IDomainEventPublisher>(), new LaterClock(later), NullLogger<AttachmentScanJob>.Instance).RunAsync(CancellationToken.None);

    private static byte[] Picture(string word = "") => [0xFF, 0xD8, 0xFF, 0xE0, .. Encoding.ASCII.GetBytes(word), .. new byte[50]];

    private string Url(ApiResponse prescription) => $"{pharmacy.Prescriptions()}/{prescription.Id}/attachments";

    private static async Task<Guid> UploadAsync(TestUser user, string url, string word = "", string expected = "Pending")
    {
        var uploaded = await user.UploadAsync(url, Picture(word));
        (uploaded.Status, uploaded["scanStatus"].GetString()).Should().Be((201, expected), uploaded.Text);
        return uploaded["attachmentId"].GetGuid();
    }

    private async Task<string?> StatusAsync(string url, Guid attachment)
        => (await pharmacy.Owner.GetAsync(url)).Body.EnumerateArray().Single(a => a.GetProperty("attachmentId").GetGuid() == attachment).GetProperty("scanStatus").GetString();

    private async Task ShouldNotOpenAsync(string url, Guid attachment)
    {
        var refused = await pharmacy.Owner.GetAsync($"{url}/{attachment}/content");
        (refused.Status, refused.Code).Should().Be((409, "PRESCRIPTIONS.ATTACHMENT_NOT_AVAILABLE"));
    }

    private async Task<bool> IsStoredAsync(Guid attachment)
    {
        var name = (await pharmacy.ScalarAsync<Guid>("SELECT file_id FROM prescriptions.prescription_attachments WHERE id = @id", ("id", attachment))).ToString("N");
        return File.Exists(Path.Combine(pharmacy.Factory.FilesPath, name[..2], name));
    }

    private Task<long> NotificationsAsync() => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE type = 'ATTACHMENT_INFECTED'");

    [Fact] // US-08-05-AC1, US-08-05-AC2, US-08-06-AC3, FR-08-020, TS-08-022, TS-08-023, TS-08-031
    public async Task A_new_file_is_closed_until_it_is_clean()
    {
        using var clamd = SwitchOn();
        var prescription = await pharmacy.PrescriptionAsync(new { patientId = await pharmacy.PatientAsync(), items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync("Controlled")) } });
        var (path, url) = (Url(prescription)[..^"/attachments".Length], Url(prescription));
        var attachment = await UploadAsync(pharmacy.Owner, url);
        var current = await pharmacy.Owner.GetAsync(path);
        current["attachments"][0].Text("scanStatus").Should().Be("Pending");
        (await pharmacy.Owner.PostAsync($"{path}/submit", null, current.ETag)).Status.Should().Be(200);
        var confirmation = new
        {
            checklistVersion = 1,
            checklist = new { prescriberAndDateLegible = true, patientIdentityMatches = true, attachmentMatchesItems = true },
            itemAcknowledgements = new[] { new { itemId = current["items"][0].GetProperty("id").GetGuid(), verified = true } },
        };
        async Task<ApiResponse> VerifyAsync() => await pharmacy.Owner.PostAsync($"{path}/verify", confirmation, (await pharmacy.Owner.GetAsync(path)).ETag);

        await ShouldNotOpenAsync(url, attachment);
        (await VerifyAsync()).Code.Should().Be("PRESCRIPTIONS.ATTACHMENT_REQUIRED");

        await RunJobAsync();

        clamd.Files.Should().ContainSingle().Which.Should().Equal(Picture());
        var clean = (await pharmacy.Owner.GetAsync(url)).Body[0];
        clean.Text("scanStatus").Should().Be("Clean");
        clean.GetProperty("scanCompletedAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(60));
        (await pharmacy.Owner.GetAsync($"{url}/{attachment}/content")).Status.Should().Be(200);
        (await VerifyAsync()).Status.Should().Be(200);

        await RunJobAsync();
        clamd.Files.Should().ContainSingle("a file is scanned once");
    }

    [Fact] // FR-08-018, FR-08-020: nobody can compare the items with a file that cannot be opened
    public async Task A_file_that_waits_is_not_part_of_the_checklist()
    {
        using var clamd = SwitchOn();
        var prescription = await pharmacy.PrescriptionAsync(new { items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync()) } });
        var path = Url(prescription)[..^"/attachments".Length];
        await UploadAsync(pharmacy.Owner, Url(prescription));
        var current = await pharmacy.Owner.GetAsync(path);
        await pharmacy.Owner.PostAsync($"{path}/submit", null, current.ETag);
        async Task<ApiResponse> VerifyAsync() => await pharmacy.Owner.PostAsync($"{path}/verify", new
        {
            checklistVersion = 1,
            checklist = new { prescriberAndDateLegible = true, patientIdentityMatches = true, attachmentMatchesItems = false },
            itemAcknowledgements = new[] { new { itemId = current["items"][0].GetProperty("id").GetGuid(), verified = true } },
        }, (await pharmacy.Owner.GetAsync(path)).ETag);

        await RunJobAsync();
        (await VerifyAsync()).Code.Should().Be("PRESCRIPTIONS.CHECKLIST_INCOMPLETE", "now the picture can be seen");

        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = 'Pending'");
        (await VerifyAsync()).Status.Should().Be(200);
    }

    [Fact] // US-08-05-AC3, US-08-06-AC3, TS-08-024
    public async Task An_infected_file_is_deleted_and_its_uploader_is_told()
    {
        using var clamd = SwitchOn();
        var (cashier, colleague) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Cashier));
        var prescription = await pharmacy.PrescriptionAsync();
        var url = Url(prescription);
        var attachment = await UploadAsync(cashier, url, "HARMFUL");
        var other = await UploadAsync(cashier, url);
        (await IsStoredAsync(attachment)).Should().BeTrue();

        await RunJobAsync();

        (await IsStoredAsync(attachment)).Should().BeFalse();
        (await IsStoredAsync(other)).Should().BeTrue();
        (await StatusAsync(url, other)).Should().Be("Clean");
        var kept = (await pharmacy.Owner.GetAsync(url)).Body.EnumerateArray().First(a => a.GetProperty("attachmentId").GetGuid() == attachment);
        (kept.Text("scanStatus"), kept.GetProperty("sizeBytes").GetInt64()).Should().Be(("Infected", Picture("HARMFUL").Length));
        await ShouldNotOpenAsync(url, attachment);

        var notification = (await cashier.GetAsync("/api/v1/notifications"))["items"].EnumerateArray().Should().ContainSingle().Subject;
        (notification.Text("type"), notification.Text("severity"), notification.Text("titleKey")).Should().Be(("ATTACHMENT_INFECTED", "Critical", "notifications:attachmentInfected.title"));
        notification.GetProperty("parameters").Text("prescriptionNumber").Should().Be(prescription["number"].GetString());
        notification.GetProperty("entity").GetProperty("id").GetGuid().Should().Be(prescription.Id);
        foreach (var user in new[] { colleague, pharmacy.Owner }) (await user.GetAsync("/api/v1/notifications"))["items"].GetArrayLength().Should().Be(0);

        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_INFECTED", prescription.Id)).Should().Be(1);
        var details = JsonSerializer.Deserialize<JsonElement>(await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.ATTACHMENT_INFECTED' AND entity_id = @p", ("p", prescription.Id)));
        (details.GetProperty("attachmentId").GetGuid(), details.Text("malwareName")).Should().Be((attachment, "Eicar-Test-Signature"));
    }

    [Fact] // two instances of the application
    public async Task Simultaneous_runs_tell_the_uploader_once()
    {
        using var clamd = SwitchOn();
        var prescription = await pharmacy.PrescriptionAsync();
        for (var i = 0; i < 3; i++) await UploadAsync(pharmacy.Owner, Url(prescription), "HARMFUL");

        for (var round = 0; round < 3; round++)
        {
            await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_attempted_at = NULL");
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RunJobAsync(TimeSpan.FromSeconds(round))));
        }

        (await NotificationsAsync()).Should().Be(3);
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_INFECTED", prescription.Id)).Should().Be(3);
    }

    [Fact] // two runs that both have the verdict: the slower one finds it recorded
    public async Task A_verdict_that_two_runs_have_is_recorded_once()
    {
        using var clamd = SwitchOn();
        var prescription = await pharmacy.PrescriptionAsync();
        await UploadAsync(pharmacy.Owner, Url(prescription), "HARMFUL");
        var gate = new TaskCompletionSource();
        clamd.Gate = gate.Task;
        var first = RunJobAsync();
        await WaitForScansAsync(clamd, 1);
        var second = RunJobAsync(TimeSpan.FromMinutes(1)); // takes the same file, because its clock is later
        await WaitForScansAsync(clamd, 2);
        gate.SetResult();
        await Task.WhenAll(first, second);

        (await NotificationsAsync()).Should().Be(1);
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_INFECTED", prescription.Id)).Should().Be(1);
    }

    private static async Task WaitForScansAsync(FakeClamd clamd, int count)
    {
        for (var i = 0; i < 200; i++)
        {
            lock (clamd.Files) if (clamd.Files.Count >= count) return;
            await Task.Delay(50);
        }

        throw new TimeoutException("The scanner got no file.");
    }

    [Fact] // a stop after the verdict, or a file that is still open: deleted at the next run
    public async Task An_infected_file_that_could_not_be_deleted_is_deleted_later()
    {
        using var clamd = SwitchOn();
        var url = Url(await pharmacy.PrescriptionAsync());
        var attachment = await UploadAsync(pharmacy.Owner, url, "HARMFUL");

        await RunJobAsync(storage: new StuckStorage(Services.GetRequiredService<IFileStorage>()));
        (await IsStoredAsync(attachment)).Should().BeTrue();
        await ShouldNotOpenAsync(url, attachment);

        Options.Host = null; // also when the scanner is gone
        await RunJobAsync();
        (await IsStoredAsync(attachment)).Should().BeFalse();
        (await NotificationsAsync()).Should().Be(1);
    }

    [Fact] // verdict, audit entry and notification belong together; a crash loses nothing
    public async Task A_failure_while_the_verdict_is_saved_leaves_the_file_waiting()
    {
        using var clamd = SwitchOn();
        var prescription = await pharmacy.PrescriptionAsync();
        var attachment = await UploadAsync(pharmacy.Owner, Url(prescription), "HARMFUL");

        await pharmacy.DuringAsync("platform.notification_recipients", Faults.Error, () => FluentActions.Awaiting(() => RunJobAsync()).Should().ThrowAsync<Exception>(), atCommit: true);
        (await StatusAsync(Url(prescription), attachment)).Should().Be("Pending");
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_INFECTED", prescription.Id)).Should().Be(0);
        (await IsStoredAsync(attachment)).Should().BeTrue();

        await RunJobAsync();
        (await StatusAsync(Url(prescription), attachment)).Should().Be("Infected");
        (await NotificationsAsync()).Should().Be(1);
    }

    [Fact] // SPEC-08 §13 case 12, US-08-05 edge case
    public async Task Without_an_answer_for_ten_minutes_the_scan_has_failed()
    {
        var clamd = SwitchOn();
        clamd.Dispose(); // the connection is refused
        var url = Url(await pharmacy.PrescriptionAsync());
        var attachment = await UploadAsync(pharmacy.Owner, url);

        await RunJobAsync();
        await RunJobAsync(TimeSpan.FromMinutes(9));
        (await StatusAsync(url, attachment)).Should().Be("Pending");

        await RunJobAsync(TimeSpan.FromMinutes(10));
        (await StatusAsync(url, attachment)).Should().Be("ScanFailed");
        await ShouldNotOpenAsync(url, attachment);

        using var back = SwitchOn();
        var again = await UploadAsync(pharmacy.Owner, url);
        await RunJobAsync(TimeSpan.FromMinutes(11));
        (await StatusAsync(url, again)).Should().Be("Clean");
        (await StatusAsync(url, attachment)).Should().Be("ScanFailed");
    }

    [Fact]
    public async Task A_file_without_a_verdict_does_not_hold_up_the_others()
    {
        using var clamd = SwitchOn();
        Options.TimeoutSeconds = 1;
        var url = Url(await pharmacy.PrescriptionAsync());
        var bad = new List<Guid>();
        foreach (var word in new[] { "SLOW", "BROKEN", "STRANGE" }) bad.Add(await UploadAsync(pharmacy.Owner, url, word));
        var limit = await UploadAsync(pharmacy.Owner, url, "COMPLEX");
        var good = await UploadAsync(pharmacy.Owner, url);

        await RunJobAsync();

        (await StatusAsync(url, good)).Should().Be("Clean");
        (await StatusAsync(url, limit)).Should().Be("ScanFailed", "asking again does not help");
        foreach (var file in bad) (await StatusAsync(url, file)).Should().Be("Pending");
        await RunJobAsync(TimeSpan.FromMinutes(10));
        foreach (var file in bad) (await StatusAsync(url, file)).Should().Be("ScanFailed");
        (await NotificationsAsync()).Should().Be(0);
    }

    [Fact] // OD-G-01: files from before the scanner are scanned too, and are closed until then
    public async Task Older_files_are_scanned_when_a_scanner_is_switched_on()
    {
        var url = Url(await pharmacy.PrescriptionAsync());
        var (harmless, harmful, broken) = (await UploadAsync(pharmacy.Owner, url, "", "NotScanned"), await UploadAsync(pharmacy.Owner, url, "HARMFUL", "NotScanned"), await UploadAsync(pharmacy.Owner, url, "BROKEN", "NotScanned"));
        await RunJobAsync(TimeSpan.FromDays(1));
        (await pharmacy.Owner.GetAsync($"{url}/{harmless}/content")).Status.Should().Be(200, "without a scanner everything stays as it was");

        SwitchOn().Dispose(); // switched on, but not running
        (await StatusAsync(url, harmless)).Should().Be("Pending");
        await ShouldNotOpenAsync(url, harmless);
        await RunJobAsync(TimeSpan.FromDays(1));
        (await StatusAsync(url, harmless)).Should().Be("Pending", "an outage must not close the older files for good");

        using var clamd = SwitchOn();
        await RunJobAsync(TimeSpan.FromDays(2));
        (await StatusAsync(url, harmless)).Should().Be("Clean");
        (await StatusAsync(url, harmful)).Should().Be("Infected");
        (await IsStoredAsync(harmful)).Should().BeFalse();
        (await StatusAsync(url, broken)).Should().Be("Pending", "its ten minutes start with the first attempt");
        await RunJobAsync(TimeSpan.FromDays(2) + TimeSpan.FromMinutes(11));
        (await StatusAsync(url, broken)).Should().Be("ScanFailed");
    }

    [Fact]
    public async Task A_file_that_waited_when_scanning_was_switched_off_is_not_trusted()
    {
        using var clamd = SwitchOn();
        var url = Url(await pharmacy.PrescriptionAsync());
        var attachment = await UploadAsync(pharmacy.Owner, url);

        Options.Host = null;
        await RunJobAsync();
        await ShouldNotOpenAsync(url, attachment);
        await RunJobAsync(TimeSpan.FromMinutes(10));

        (await StatusAsync(url, attachment)).Should().Be("ScanFailed");
        await UploadAsync(pharmacy.Owner, url, "", "NotScanned");
    }

    [Fact] // a missing or locked file is a problem of the storage, not a verdict
    public async Task A_file_that_cannot_be_read_gets_no_verdict()
    {
        using var clamd = SwitchOn();
        var url = Url(await pharmacy.PrescriptionAsync());
        var attachment = await UploadAsync(pharmacy.Owner, url);
        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET file_id = gen_random_uuid()");

        await RunJobAsync();

        (await StatusAsync(url, attachment)).Should().Be("Pending");
        clamd.Files.Should().BeEmpty();
    }
}
