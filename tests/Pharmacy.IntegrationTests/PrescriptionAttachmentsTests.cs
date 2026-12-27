using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.5: attachments of prescriptions (US-08-05, US-08-06). Without a malware scanner; AttachmentScanTests has the tests with one.</summary>
public sealed class PrescriptionAttachmentsTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[100]];
    private static readonly byte[] Heic = [0, 0, 0, 0x18, .. "ftypheic"u8, .. new byte[20]];

    private string Url(ApiResponse prescription) => $"{pharmacy.Prescriptions()}/{prescription.Id}/attachments";

    private static string Content(string url, ApiResponse attachment) => $"{url}/{attachment["attachmentId"].GetGuid()}/content";

    private async Task<HttpResponseMessage> OpenAsync(TestUser user, string url)
    {
        var client = pharmacy.Client();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Token);
        return await client.GetAsync(url);
    }

    private int StoredFiles => Directory.Exists(pharmacy.Factory.FilesPath) ? Directory.GetFiles(pharmacy.Factory.FilesPath, "*", SearchOption.AllDirectories).Length : 0;

    [Fact] // US-08-05-AC1, US-08-06-AC1, TS-08-022, TS-08-029
    public async Task Upload_and_open_an_image()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var patient = await pharmacy.PatientAsync();
        var prescription = await pharmacy.PrescriptionAsync(new { patientId = patient });
        var url = Url(prescription);
        var uploaded = await pharmacist.UploadAsync(url, Jpeg);

        uploaded.Status.Should().Be(201, uploaded.Text);
        (uploaded["contentType"].GetString(), uploaded["sizeBytes"].GetInt64(), uploaded["scanStatus"].GetString()).Should().Be(("image/jpeg", Jpeg.Length, "NotScanned"));
        uploaded["sha256"].GetString().Should().Be(Convert.ToHexStringLower(SHA256.HashData(Jpeg)));
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_ADDED", prescription.Id)).Should().Be(1);

        var detail = await pharmacist.GetAsync(url[..^"/attachments".Length]);
        detail["attachments"][0].Text("sha256").Should().Be(uploaded["sha256"].GetString());
        detail.ETag.Should().NotBe(prescription.ETag, "nobody may verify without having seen the new attachment");
        detail.Text.Should().NotContain("fileId");
        (await pharmacist.GetAsync(url)).Body.GetArrayLength().Should().Be(1);

        var logged = await pharmacy.AccessLogCountAsync(patient);
        using var opened = await OpenAsync(pharmacist, Content(url, uploaded));
        (await opened.Content.ReadAsByteArrayAsync()).Should().Equal(Jpeg);
        opened.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        opened.Content.Headers.ContentDisposition!.ToString().Should().Be($"inline; filename=\"{prescription["number"].GetString()}.jpeg\"");
        opened.Headers.CacheControl!.NoStore.Should().BeTrue();
        opened.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(logged + 1);
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_VIEWED", prescription.Id)).Should().Be(1);
    }

    [Fact] // DATABASE-DESIGN §8.4: the second attempt must store the whole picture again
    public async Task A_picture_is_complete_when_the_upload_was_repeated_after_a_deadlock()
    {
        var url = Url(await pharmacy.PrescriptionAsync());
        ApiResponse uploaded = null!;
        await pharmacy.DuringAsync("prescriptions.prescription_attachments", Faults.Deadlock(1), async () => uploaded = await pharmacy.Owner.UploadAsync(url, Jpeg));

        uploaded.Status.Should().Be(201, uploaded.Text);
        using var opened = await OpenAsync(pharmacy.Owner, Content(url, uploaded));
        (await opened.Content.ReadAsByteArrayAsync()).Should().Equal(Jpeg);
    }

    [Fact] // US-08-05-AC4, AC5, TS-08-025, TS-08-026, SEC-I-06
    public async Task Refused_files_are_not_stored()
    {
        var url = Url(await pharmacy.PrescriptionAsync());
        (await pharmacy.Owner.UploadAsync(url, Heic, "rx.heic", "application/octet-stream"))["contentType"].GetString().Should().Be("image/heic");
        var before = StoredFiles;

        foreach (var file in new[] { [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0, 4, 0, 0, 0], [], Encoding.UTF8.GetBytes("<svg onload=alert(1)></svg>") })
        {
            var refused = await pharmacy.Owner.UploadAsync(url, file);
            (refused.Status, refused.Code).Should().Be((415, "PRESCRIPTIONS.ATTACHMENT_TYPE_NOT_ALLOWED"));
        }

        var large = await pharmacy.Owner.UploadAsync(url, [.. "%PDF-1.7"u8, .. new byte[11 * 1024 * 1024]], "rx.pdf", "application/pdf");
        (large.Status, large.Code).Should().Be((413, "PRESCRIPTIONS.ATTACHMENT_TOO_LARGE"));
        StoredFiles.Should().Be(before);
    }

    [Fact] // US-08-05-AC5, TS-08-026: the limit also holds for simultaneous uploads
    public async Task The_number_of_attachments_is_limited()
    {
        var url = Url(await pharmacy.PrescriptionAsync());
        for (var i = 0; i < 8; i++) (await pharmacy.Owner.UploadAsync(url, Jpeg)).Status.Should().Be(201);
        var before = StoredFiles;

        var last = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => pharmacy.Owner.UploadAsync(url, Jpeg)));

        last.Select(r => r.Status).Should().BeEquivalentTo([201, 201, 422, 422]);
        last.Where(r => r.Status == 422).Should().OnlyContain(r => r.Code == "PRESCRIPTIONS.ATTACHMENT_LIMIT_REACHED");
        StoredFiles.Should().Be(before + 2);
        (await pharmacy.Owner.GetAsync(url)).Body.EnumerateArray().Should().OnlyContain(a => a.GetProperty("isDuplicate").GetBoolean());
    }

    [Fact] // US-08-05-AC6, AC7, TS-08-027, TS-08-028
    public async Task Attachments_are_removed_before_verification_only()
    {
        var prescription = await pharmacy.PrescriptionAsync();
        var url = Url(prescription);
        var first = await pharmacy.Owner.UploadAsync(url, Jpeg);
        var second = await pharmacy.Owner.UploadAsync(url, Heic);
        var files = StoredFiles;

        (await pharmacy.Owner.DeleteAsync($"{url}/{first["attachmentId"].GetGuid()}")).Status.Should().Be(204);
        (await pharmacy.Owner.DeleteAsync($"{url}/{first["attachmentId"].GetGuid()}")).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        StoredFiles.Should().Be(files, "the file is kept");
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.ATTACHMENT_REMOVED", prescription.Id)).Should().Be(1);
        (await pharmacy.Owner.GetAsync(url)).Body.GetArrayLength().Should().Be(1);
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        (await pharmacist.GetAsync(Content(url, first))).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        using var auditor = await OpenAsync(pharmacy.Owner, Content(url, first));
        ((int)auditor.StatusCode).Should().Be(200, "the owner may read the audit log");

        await pharmacy.SetStatusAsync(prescription.Id, "Verified");
        var locked = await pharmacy.Owner.DeleteAsync($"{url}/{second["attachmentId"].GetGuid()}");
        (locked.Status, locked.Code).Should().Be((409, "PRESCRIPTIONS.ATTACHMENT_LOCKED"));
        (await pharmacy.Owner.UploadAsync(url, Jpeg)).Status.Should().Be(201, "more evidence is welcome");
        (await pharmacy.Owner.GetAsync(url[..^"/attachments".Length]))["status"].GetString().Should().Be("Verified");

        await pharmacy.SetStatusAsync(prescription.Id, "Cancelled");
        var closed = await pharmacy.Owner.UploadAsync(url, Jpeg);
        (closed.Status, closed.Code).Should().Be((409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION"));
        (await pharmacy.Owner.PostAsync(url)).Status.Should().BeOneOf(400, 415);
    }

    [Theory] // US-08-06-AC3, TS-08-031
    [InlineData("Pending", 409)]
    [InlineData("Infected", 409)]
    [InlineData("ScanFailed", 409)]
    [InlineData("Clean", 200)]
    public async Task Only_a_usable_file_can_be_opened(string scanStatus, int status)
    {
        var url = Url(await pharmacy.PrescriptionAsync());
        var attachment = await pharmacy.Owner.UploadAsync(url, Jpeg);
        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = @s WHERE id = @id", ("s", scanStatus), ("id", attachment["attachmentId"].GetGuid()));

        var response = await pharmacy.Owner.GetAsync(Content(url, attachment));
        response.Status.Should().Be(status);
        response.Code.Should().Be(status == 200 ? null : "PRESCRIPTIONS.ATTACHMENT_NOT_AVAILABLE");
    }

    [Fact] // BR-08-020, US-08-05 error scenario, SPEC-08 §11.2, SEC-T-08
    public async Task A_file_is_not_shown_without_a_log_entry_or_through_another_prescription()
    {
        var prescription = await pharmacy.PrescriptionAsync(new { patientId = await pharmacy.PatientAsync() });
        var url = Url(prescription);
        var attachment = await pharmacy.Owner.UploadAsync(url, Jpeg);

        (await pharmacy.Owner.GetAsync(Content(Url(await pharmacy.PrescriptionAsync()), attachment))).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        (await pharmacy.Owner.GetAsync(Content(url, attachment).Replace(pharmacy.BranchId.ToString(), pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal))).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        (await pharmacy.Owner.GetAsync(url.Replace(pharmacy.BranchId.ToString(), pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal))).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");

        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            (await pharmacy.Owner.GetAsync(Content(url, attachment))).Code.Should().Be("PATIENTS.ACCESS_LOG_UNAVAILABLE");
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }

        await pharmacy.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET file_id = gen_random_uuid() WHERE id = @id", ("id", attachment["attachmentId"].GetGuid()));
        var missing = await pharmacy.Owner.GetAsync(Content(url, attachment));
        (missing.Status, missing.Code).Should().Be((503, "PRESCRIPTIONS.PROVIDER_UNAVAILABLE"));
    }
}
