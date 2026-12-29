using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Patients.Infrastructure.Medical;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

internal static class ExportRuns
{
    /// <summary>What the job does at its next tick.</summary>
    public static Task RunExportsAsync(this TestPharmacy pharmacy)
        => pharmacy.Factory.Services.GetServices<IBackgroundJob>().OfType<FileExportJob>().Single().RunAsync(CancellationToken.None);

    public static async Task<(byte[] Content, string Name, string Type)> DownloadAsync(this TestUser user, Guid export)
    {
        using var client = user.Pharmacy.Client();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Token);
        using var answer = await client.GetAsync(new Uri($"/api/v1/exports/{export}/file", UriKind.Relative));
        answer.IsSuccessStatusCode.Should().BeTrue(await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadAsByteArrayAsync(), answer.Content.Headers.ContentDisposition!.FileName!, answer.Content.Headers.ContentType!.ToString());
    }
}

/// <summary>A copy of everything about a patient, for the patient (US-07-16). State, download, expiry and restart: FileExportTests.</summary>
public sealed class PatientExportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task<ApiResponse> PatientAsync(string name = "Copy Patient", object? more = null)
    {
        var body = JsonSerializer.SerializeToNode(more ?? new { })!.AsObject();
        (body["fullName"], body["mobilePhone"]) = (name, "01012345678");
        body["confirmNotDuplicate"] = true;
        var patient = await pharmacy.Owner.PostAsync("/api/v1/patients", body);
        (await pharmacy.Owner.PostAsync($"/api/v1/patients/{patient.Id}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal", note = "At the counter" })).Status.Should().Be(201);
        return patient;
    }

    private Task<ApiResponse> RequestAsync(Guid patient, TestUser? by = null, string? key = null) => (by ?? pharmacy.Owner).PostAsync($"/api/v1/patients/{patient}/exports", key: key ?? CashDrawer.NewKey());

    private async Task<JsonElement> FileAsync(Guid patient)
    {
        var requested = await RequestAsync(patient);
        requested.Status.Should().Be(202, requested.Text);
        await pharmacy.RunExportsAsync();
        return JsonElement.Parse((await pharmacy.Owner.DownloadAsync(requested.Id)).Content);
    }

    private Task<string> LogAsync(Guid patient) => pharmacy.ScalarAsync<string>(
        "SELECT coalesce(string_agg(concat_ws(' ', access_type, array_to_string(data_categories, ','), user_id), '|' ORDER BY seq), '') FROM patients.patient_access_logs WHERE patient_id = @p AND access_type = 'Export'", ("p", patient));

    [Fact] // US-07-16-AC1, AC2, AC3, AC4, TS-07-103, TS-07-104, TS-07-105, TS-07-106
    public async Task The_file_has_everything_about_the_patient_and_nothing_else()
    {
        var owner = pharmacy.Owner;
        var (patient, stranger) = (await PatientAsync("منى Copy", new { email = "copy@patient.example", dateOfBirth = "1980-05-01" }), await PatientAsync("Stranger Danger"));
        var (url, ingredient, medicine) = ($"/api/v1/patients/{patient.Id}", await pharmacy.IngredientAsync(), await pharmacy.InStockAsync(200));
        var medicineUrl = $"{CatalogData.Medicines}/{medicine}";
        await owner.PutAsync($"{medicineUrl}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, (await owner.GetAsync(medicineUrl)).ETag);
        var allergy = await owner.PostAsync($"{url}/allergies", new { activeIngredientId = ingredient, reaction = "Rash", severity = "Severe", source = "PatientReported" });
        var latex = await owner.PostAsync($"{url}/allergies", new { substanceText = "Latex", severity = "Mild", source = "Document" });
        await owner.PostAsync($"{url}/allergies/{latex.Id}/status", new { status = "Inactive", reason = "Tolerated since" });
        await owner.PostAsync($"{url}/conditions", new { name = "Hypertension", onsetYear = 2019 });
        await owner.PostAsync($"{url}/notes", new { text = "يفضل الشراب" });
        await owner.PostAsync($"/api/v1/patients/{stranger.Id}/notes", new { text = "Not for others" });
        var rx = await pharmacy.VerifiedAsync(patient.Id, PrescriptionData.Item(medicine, 3));
        var drawer = await CashDrawer.OpenAsync(owner);
        object Body(Guid to, object line, bool acknowledge) => new
        {
            cashSessionId = drawer.Id, patientId = to, lines = new[] { line }, payments = new[] { Cash(10) }, expectedTotal = 10,
            allergyAcknowledgements = acknowledge ? new[] { new { medicineId = medicine, allergyId = allergy.Id, reasonCode = "PrescriberConfirmed" } } : [],
        };
        var sale = Completed(await owner.PostAsync(pharmacy.Url(), Body(patient.Id, rx.Dispense(medicine), true), key: CashDrawer.NewKey()));
        var foreign = Completed(await owner.PostAsync(pharmacy.Url(), Body(stranger.Id, Line(medicine), false), key: CashDrawer.NewKey()));
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(4)]));

        var requested = await RequestAsync(patient.Id);
        requested.Status.Should().Be(202, requested.Text);
        requested["status"].GetString().Should().Be("Queued");
        (await owner.GetAsync($"/api/v1/exports/{requested.Id}/file")).Code.Should().Be("EXPORTS.NOT_READY");
        (await LogAsync(patient.Id)).Should().BeEmpty("nobody got anything yet");
        await pharmacy.RunExportsAsync();

        var state = await owner.GetAsync($"/api/v1/exports/{requested.Id}");
        state["status"].GetString().Should().Be("Completed");
        (state["expiresAt"].GetDateTimeOffset() - state["completedAt"].GetDateTimeOffset()).Should().Be(TimeSpan.FromDays(7));
        var (content, name, type) = await owner.DownloadAsync(requested.Id);
        (name, type).Should().Be(($"{patient["patientCode"].GetString()}.json", "application/json; charset=utf-8"));
        var text = Encoding.UTF8.GetString(content);
        var file = JsonElement.Parse(text);
        file.EnumerateObject().Select(p => p.Name).Should().Equal(
            "schemaVersion", "generatedAt", "demographics", "consents", "allergies", "conditions", "notes", "medicationHistory", "prescriptionLinks", "allergyAcknowledgements");
        var demographics = file.GetProperty("demographics");
        (demographics.Text("fullName"), demographics.Text("mobilePhone"), demographics.Text("dateOfBirth"), demographics.Text("allergyStatus"), demographics.IsNull("nationalId"))
            .Should().Be(("منى Copy", "+201012345678", "1980-05-01", "HasAllergies", true));
        file.GetProperty("consents")[0].Text("note").Should().Be("At the counter");
        file.GetProperty("allergies").EnumerateArray().Select(a => (a.Text("substanceText"), a.Text("status"))).Should().Equal((null, "Active"), ("Latex", "Inactive"));
        file.GetProperty("allergies")[0].Text("ingredientNameEn").Should().NotBeNullOrEmpty();
        file.GetProperty("conditions")[0].Text("name").Should().Be("Hypertension");
        file.GetProperty("notes")[0].Text("text").Should().Be("يفضل الشراب");
        var bought = file.GetProperty("medicationHistory").EnumerateArray().Single();
        (bought.Text("saleNumber"), bought.GetProperty("quantityBaseUnits").GetInt32(), bought.GetProperty("returnedQuantityBaseUnits").GetInt32(), bought.Text("prescriptionNumber"))
            .Should().Be((sale["invoiceNumber"].GetString(), 10, 4, rx["number"].GetString()));
        file.GetProperty("prescriptionLinks")[0].Text("number").Should().Be(rx["number"].GetString());
        file.GetProperty("allergyAcknowledgements")[0].Text("reasonCode").Should().Be("PrescriberConfirmed");
        text.Should().Contain("يفضل", "Arabic stays readable").And.NotContain("Stranger").And.NotContain("Not for others").And.NotContain(foreign["invoiceNumber"].GetString())
            .And.NotContain("owner@example.eg").And.NotContain("Omar Owner").And.NotContain(pharmacy.OwnerId.ToString());

        (await LogAsync(patient.Id)).Should().Be($"Export FullExport {pharmacy.OwnerId}", "one entry for one file, not for the download");
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(after_json ->> 'outcome', ',' ORDER BY occurred_at) FROM platform.audit_logs WHERE action = 'PATIENTS.DATA_EXPORTED' AND entity_id = @p", ("p", patient.Id)))
            .Should().Be("Requested,Completed,Downloaded");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE parameters::text LIKE '%Copy%'")).Should().Be(0);
    }

    [Fact] // US-07-16-AC5, TS-07-107
    public async Task The_same_key_asks_for_one_file()
    {
        var (patient, key) = (await PatientAsync(), CashDrawer.NewKey());
        var answers = await Task.WhenAll(RequestAsync(patient.Id, key: key), RequestAsync(patient.Id, key: key));
        answers.Select(a => a.Id).Distinct().Should().ContainSingle();
        await pharmacy.RunExportsAsync();
        await pharmacy.RunExportsAsync();
        (await LogAsync(patient.Id)).Split('|').Should().ContainSingle();
        (await pharmacy.Owner.PostAsync($"/api/v1/patients/{patient.Id}/exports")).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await RequestAsync(Guid.NewGuid())).Code.Should().Be("PATIENTS.NOT_FOUND");
    }

    [Fact] // US-07-16-AC6, TS-07-108
    public async Task Only_the_owner_exports()
    {
        var patient = await PatientAsync();
        foreach (var role in new[] { SystemRoles.Manager, SystemRoles.Pharmacist, SystemRoles.Cashier })
        {
            var denied = await RequestAsync(patient.Id, await pharmacy.UserAsync(role));
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), role);
        }
    }

    [Fact] // US-07-16-AC2 with US-07-05-AC2: no entry, no file
    public async Task Without_a_log_entry_there_is_no_file()
    {
        var patient = await PatientAsync();
        var requested = await RequestAsync(patient.Id);
        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            for (var i = 0; i < FileExportJob.MaxAttempts; i++)
            {
                await FluentActions.Awaiting(pharmacy.RunExportsAsync).Should().ThrowAsync<AggregateException>();
            }
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }

        var state = await pharmacy.Owner.GetAsync($"/api/v1/exports/{requested.Id}");
        (state["status"].GetString(), state["failureCode"].GetString()).Should().Be(("Failed", "EXPORTS.GENERATION_FAILED"));
        (await pharmacy.Owner.GetAsync($"/api/v1/exports/{requested.Id}/file")).Code.Should().Be("EXPORTS.FAILED");
    }

    [Fact] // US-07-16 edge case, SPEC-07 edge case 12
    public async Task The_national_id_is_in_the_file_only_while_it_is_collected()
    {
        const string settings = "/api/v1/settings/organization";
        await pharmacy.SetAsync(settings, "CollectNationalId", true);
        var patient = await PatientAsync(more: new { nationalId = "29001011234567" });
        (await FileAsync(patient.Id)).GetProperty("demographics").Text("nationalId").Should().Be("29001011234567");
        await pharmacy.SetAsync(settings, "CollectNationalId", false);
        (await FileAsync(patient.Id)).GetProperty("demographics").Text("nationalId").Should().Be("hidden-by-setting");
    }

    [Fact] // US-07-16 edge case, US-07-17 edge case (existing files), also when both happen at the same moment
    public async Task After_the_anonymization_a_file_has_only_coded_data()
    {
        var patient = await PatientAsync("Fading Person");
        var url = $"/api/v1/patients/{patient.Id}";
        await pharmacy.Owner.PostAsync($"{url}/allergies", new { substanceText = "Latex", severity = "Mild", source = "Document" });
        var early = await RequestAsync(patient.Id);

        // The file is written with the person in it, and before it is finished the patient is anonymized.
        var kind = pharmacy.Factory.Services.GetServices<IFileExportKind>().OfType<PatientDataExport>().Single();
        var actor = (await pharmacy.Factory.Services.GetRequiredService<IActorLoader>().LoadAsync(pharmacy.OwnerId, CancellationToken.None))! with { CorrelationId = "job" };
        var export = new FileExport(early.Id, pharmacy.OrganizationId, null, pharmacy.OwnerId, kind.Kind, await pharmacy.ScalarAsync<string>("SELECT parameters::text FROM platform.file_exports WHERE id = @id", ("id", early.Id)), "job", ExportStatus.Queued,
            null, null, null, null, null, DateTimeOffset.UtcNow, null, null);
        using var written = new MemoryStream();
        var file = (await kind.WriteAsync(actor, export, written, CancellationToken.None)).Value!;
        Encoding.UTF8.GetString(written.ToArray()).Should().Contain("Fading Person");
        (await pharmacy.Owner.PostAsync($"{url}/anonymize", new { confirmationCode = patient["patientCode"].GetString(), reason = "Patient erasure request" }, key: CashDrawer.NewKey())).Status.Should().Be(200);
        var db = pharmacy.Factory.Services.GetRequiredService<Db>();
        await FluentActions.Awaiting(() => db.TransactAsync(async s =>
        {
            await kind.OnFinishedAsync(s, actor, export with { Status = ExportStatus.Completed, FileName = file.FileName });
            return BuildingBlocks.Domain.Result.Success();
        })).Should().ThrowAsync<InvalidOperationException>("the file must be written again");

        await pharmacy.RunExportsAsync();
        var (content, name, _) = await pharmacy.Owner.DownloadAsync(early.Id);
        name.Should().Be($"{patient["patientCode"].GetString()}-anonymized.json");
        var text = Encoding.UTF8.GetString(content);
        text.Should().NotContain("Fading").And.NotContain("Latex").And.NotContain("1012345678").And.Contain("Anonymized patient").And.Contain("Mild");
    }

    [Fact] // NFR-07-005, TS-07-104
    public async Task Five_thousand_entries_take_less_than_a_minute()
    {
        var patient = await PatientAsync();
        await pharmacy.ExecuteAsync("""
            INSERT INTO patients.patient_notes (id, organization_id, patient_id, text, author_id, author_name, created_at)
            SELECT gen_random_uuid(), @o, @p, 'Note ' || n, @u, 'Omar', now() FROM generate_series(1, 5000) n
            """, ("o", pharmacy.OrganizationId), ("p", patient.Id), ("u", pharmacy.OwnerId));
        var started = System.Diagnostics.Stopwatch.StartNew();
        (await FileAsync(patient.Id)).GetProperty("notes").GetArrayLength().Should().Be(5000);
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(60));
    }
}
