using System.Text.Json;
using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Chronic conditions and notes of a patient (US-07-08, US-07-09).</summary>
public sealed class PatientMedicalRecordTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Secret = "zzsecret";

    /// <summary>The URL of a new patient born in 1980, who agreed to the storage of medical data unless told otherwise.</summary>
    private async Task<string> PatientAsync(bool consent = true)
    {
        var patient = await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = "Record Patient", mobilePhone = "01012345678", birthYear = 1980, confirmNotDuplicate = true });
        var url = $"/api/v1/patients/{patient.Id}";
        if (consent)
        {
            await ConsentAsync(url, "Granted");
        }

        return url;
    }

    private async Task ConsentAsync(string url, string status)
        => (await pharmacy.Owner.PostAsync($"{url}/consents", new { purpose = "MedicalDataStorage", status, method = "Verbal" })).Status.Should().Be(201);

    private static Guid IdOf(string patientUrl) => Guid.Parse(patientUrl[^36..]);

    private Task<string> LogAsync(string patientUrl) => pharmacy.ScalarAsync<string>(
        "SELECT coalesce(string_agg(access_type || ' ' || array_to_string(data_categories, ',') || ' ' || user_id, '|' ORDER BY seq), '') FROM patients.patient_access_logs WHERE patient_id = @p", ("p", IdOf(patientUrl)));

    private Task<string> AuditAsync(Guid entityId) => pharmacy.ScalarAsync<string>(
        "SELECT string_agg(action || coalesce(before_json::text, '') || after_json::text, ' ' ORDER BY occurred_at) FROM platform.audit_logs WHERE entity_id = @e", ("e", entityId));

    [Fact] // US-07-08-AC1, TS-07-058
    public async Task Record_and_edit_a_condition()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var url = await PatientAsync();

        var created = await pharmacist.PostAsync($"{url}/conditions", new { name = $" Hypertension {Secret} ", code = "I10", codeSystem = "ICD-10", onsetYear = 2019 });

        created.Status.Should().Be(201, created.Text);
        created["status"].GetString().Should().Be("Active");
        created["recordedBy"].GetGuid().Should().Be(pharmacist.Id);
        created["name"].GetString().Should().Be($"Hypertension {Secret}");
        var edit = new { name = $"Hypertension {Secret}", code = "I10", codeSystem = "ICD-10", onsetYear = 2020 };
        (await pharmacist.PutAsync($"{url}/conditions/{created.Id}", edit)).Status.Should().Be(428);
        (await pharmacist.PutAsync($"{url}/conditions/{created.Id}", edit, "\"1\"")).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await pharmacist.PutAsync($"{await PatientAsync()}/conditions/{created.Id}", edit, created.ETag)).Code.Should().Be("PATIENTS.NOT_FOUND", "the condition belongs to another patient");
        (await pharmacist.PutAsync($"{url}/conditions/{created.Id}", edit, created.ETag))["onsetYear"].GetInt32().Should().Be(2020);

        var audits = await AuditAsync(created.Id);
        audits.Should().Contain("""["name", "code", "codeSystem", "onsetYear"]""").And.Contain("""["onsetYear"]""").And.NotContain(Secret).And.NotContain("I10");
        await pharmacist.PostAsync($"{url}/conditions", new { name = $"Hypertension {Secret}" });
        (await pharmacist.GetAsync($"{url}/conditions"))["items"].GetArrayLength().Should().Be(2, "the same name twice is allowed");
    }

    [Fact] // US-07-08-AC2, TS-07-059
    public async Task A_condition_is_resolved_or_marked_as_a_mistake_and_never_deleted()
    {
        var url = await PatientAsync();
        var condition = await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = "Asthma" });
        var other = await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = "Gout" });
        var status = $"{url}/conditions/{condition.Id}/status";

        (await pharmacy.Owner.PostAsync(status, new { status = "Resolved" })).FieldError("reason").Should().Be("PATIENTS.REASON_REQUIRED");
        (await pharmacy.Owner.PostAsync(status, new { status = "Gone", reason = "Long enough" })).FieldError("status").Should().Be("PATIENTS.INVALID_CONDITION");
        (await pharmacy.Owner.PostAsync(status, new { status = "Active", reason = "Same status" })).Code.Should().Be("PATIENTS.STATUS_UNCHANGED");
        var resolved = await pharmacy.Owner.PostAsync(status, new { status = "Resolved", reason = "No attack since 2020" });
        (resolved["status"].GetString(), resolved["statusReason"].GetString()).Should().Be(("Resolved", "No attack since 2020"));
        (await pharmacy.Owner.PostAsync(status, new { status = "EnteredInError", reason = "Wrong patient" }))["status"].GetString().Should().Be("EnteredInError");
        (await pharmacy.Owner.DeleteAsync($"{url}/conditions/{condition.Id}")).Status.Should().Be(405);

        var items = (await pharmacy.Owner.GetAsync($"{url}/conditions"))["items"].EnumerateArray().ToList();
        items.Select(i => i.Text("name")).Should().Equal("Gout", "Asthma");
        items[1].Text("status").Should().Be("EnteredInError");
        (await pharmacy.AuditCountAsync("PATIENTS.MEDICAL_DATA_CHANGED", condition.Id)).Should().Be(3);
        other.Status.Should().Be(201);
    }

    [Fact] // US-07-08-AC3, TS-07-060
    public async Task Selling_medicines_to_a_patient_records_no_condition()
    {
        var url = await PatientAsync();
        var insulin = await pharmacy.InStockAsync(100);
        var drawer = await pharmacy.DrawerAsync();
        for (var i = 0; i < 3; i++)
        {
            Completed(await drawer.User.PostAsync(pharmacy.Url(), new { cashSessionId = drawer.Id, patientId = IdOf(url), lines = new[] { Line(insulin) }, payments = new[] { Cash(10) }, expectedTotal = 10 }, key: CashDrawer.NewKey()));
        }

        (await pharmacy.Owner.GetAsync($"{url}/conditions"))["items"].GetArrayLength().Should().Be(0);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_conditions WHERE patient_id = @p", ("p", IdOf(url)))).Should().Be(0);
    }

    [Fact] // US-07-08-AC4, US-07-03-AC4, TS-07-061, FR-07-011
    public async Task Conditions_and_notes_need_consent()
    {
        var url = await PatientAsync(consent: false);
        var condition = new { name = "Asthma" };
        foreach (var (path, body) in new (string, object)[] { ("conditions", condition), ("notes", new { text = "Prefers syrups" }) })
        {
            var refused = await pharmacy.Owner.PostAsync($"{url}/{path}", body);
            (refused.Status, refused.Code).Should().Be((422, "PATIENTS.CONSENT_REQUIRED"));
        }

        (await LogAsync(url)).Should().BeEmpty();
        await ConsentAsync(url, "Granted");
        var recorded = await pharmacy.Owner.PostAsync($"{url}/conditions", condition);
        await ConsentAsync(url, "Withdrawn");
        (await pharmacy.Owner.PutAsync($"{url}/conditions/{recorded.Id}", condition, recorded.ETag)).Code.Should().Be("PATIENTS.CONSENT_REQUIRED");
        (await pharmacy.Owner.PostAsync($"{url}/conditions/{recorded.Id}/status", new { status = "EnteredInError", reason = "Wrong patient" })).Code.Should().Be("PATIENTS.CONSENT_REQUIRED");
    }

    [Fact] // US-07-08-AC5 and its error scenarios, VR-07-019, VR-07-023
    public async Task Invalid_conditions_are_refused()
    {
        var url = await PatientAsync();
        (await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = "Asthma", onsetYear = 1975 })).FieldError("onsetYear").Should().Be("PATIENTS.INVALID_CONDITION");
        var invalid = await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = " ", codeSystem = "ICD-10", onsetYear = 3000 });
        (invalid.Status, invalid.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        invalid["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("name", "code", "onsetYear");
        (await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = new string('n', 201) })).FieldError("name").Should().Be("PATIENTS.INVALID_CONDITION");
        await pharmacy.Owner.PostAsync($"{url}/deactivate", new { reason = "Moved abroad" });
        (await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = "Asthma" })).Code.Should().Be("PATIENTS.PATIENT_INACTIVE");
        (await pharmacy.Owner.PostAsync($"{url}/notes", new { text = "Prefers syrups" })).Code.Should().Be("PATIENTS.PATIENT_INACTIVE");
    }

    [Fact] // US-07-08-AC6, US-07-09-AC5, US-07-05-AC1, TS-07-063, TS-07-068
    public async Task Reading_is_logged_and_needs_the_permission()
    {
        var url = await PatientAsync();
        var (pharmacist, manager, cashier) = (await pharmacy.UserAsync(SystemRoles.Pharmacist), await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.UserAsync(SystemRoles.Cashier));
        foreach (var path in new[] { "conditions", "notes" })
        {
            var denied = await cashier.GetAsync($"{url}/{path}");
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        }

        (await manager.PostAsync($"{url}/conditions", new { name = "Asthma" })).Status.Should().Be(403, "a manager reads medical data but does not change it");
        (await LogAsync(url)).Should().BeEmpty();
        (await pharmacist.GetAsync($"{url}/conditions")).Status.Should().Be(200);
        (await pharmacist.GetAsync($"{url}/notes")).Status.Should().Be(200);
        (await LogAsync(url)).Should().Be($"View Conditions {pharmacist.Id}|View Notes {pharmacist.Id}");
        (await pharmacist.PostAsync($"{url}/notes", new { text = "Prefers syrups" })).Status.Should().Be(201);
        (await LogAsync(url)).Split('|').Should().HaveCount(3, "the answer to a change contains medical data too");
    }

    [Fact] // US-07-05-AC2 for conditions and notes
    public async Task Without_a_log_entry_nothing_is_returned_or_changed()
    {
        var url = await PatientAsync();
        await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = Secret });
        await pharmacy.Owner.PostAsync($"{url}/notes", new { text = Secret });
        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            foreach (var response in new[]
            {
                await pharmacy.Owner.GetAsync($"{url}/conditions"),
                await pharmacy.Owner.GetAsync($"{url}/notes"),
                await pharmacy.Owner.PostAsync($"{url}/conditions", new { name = Secret }),
                await pharmacy.Owner.PostAsync($"{url}/notes", new { text = Secret }),
            })
            {
                (response.Status, response.Code).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE"));
                response.Text.Should().NotContain(Secret);
            }
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }

        (await pharmacy.Owner.GetAsync($"{url}/conditions"))["items"].GetArrayLength().Should().Be(1);
        (await pharmacy.Owner.GetAsync($"{url}/notes"))["items"].GetArrayLength().Should().Be(1);
    }

    [Fact] // US-07-09-AC1, AC2, TS-07-064, TS-07-065
    public async Task Notes_are_added_and_amended()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var url = await PatientAsync();
        var text = $"{Secret} {new string('n', 291)}";

        var note = await pharmacist.PostAsync($"{url}/notes", new { text });

        note.Status.Should().Be(201, note.Text);
        (note["text"].GetString(), note["authorId"].GetGuid(), note["branchId"].GetGuid()).Should().Be((text, pharmacist.Id, pharmacy.BranchId));
        note["createdAt"].GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        (await AuditAsync(note.Id)).Should().Contain("""["text"]""").And.NotContain(Secret);

        var newer = await pharmacist.PostAsync($"{url}/notes", new { text = "Asks for sugar-free syrups" });
        var amendment = await pharmacy.Owner.PostAsync($"{url}/notes", new { text = "Corrected", amendsNoteId = note.Id });
        amendment["amendsNoteId"].GetGuid().Should().Be(note.Id);
        var again = await pharmacist.PostAsync($"{url}/notes", new { text = "Corrected again", amendsNoteId = amendment.Id });

        var items = (await pharmacist.GetAsync($"{url}/notes"))["items"].EnumerateArray().ToList();
        items.Select(i => i.GetProperty("id").GetGuid()).Should().Equal(newer.Id, note.Id, amendment.Id, again.Id);
        items.Select(i => i.GetProperty("isAmended").GetBoolean()).Should().Equal(false, true, true, false);
        items[1].Text("text").Should().Be(text, "the original stays as it was");
    }

    [Fact] // US-07-09-AC3, TS-07-066
    public async Task Notes_never_change()
    {
        var url = await PatientAsync();
        var note = await pharmacy.Owner.PostAsync($"{url}/notes", new { text = "Prefers syrups" });
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            (await pharmacy.Owner.SendAsync(method, $"{url}/notes/{note.Id}", method == HttpMethod.Delete ? null : new { text = "Changed" })).Status.Should().Be(405);
        }

        foreach (var sql in new[] { "UPDATE patients.patient_notes SET text = 'x'", "UPDATE patients.patient_notes SET text = '', author_name = 'x'", "DELETE FROM patients.patient_notes", "TRUNCATE patients.patient_notes" })
        {
            await pharmacy.Invoking(p => p.ExecuteAsync(sql)).Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
        }

        (await pharmacy.Owner.GetAsync($"{url}/notes"))["items"][0].Text("text").Should().Be("Prefers syrups");
    }

    [Fact] // US-07-09-AC4, TS-07-067
    public async Task Invalid_notes_are_refused()
    {
        var (url, other) = (await PatientAsync(), await PatientAsync());
        var foreign = await pharmacy.Owner.PostAsync($"{other}/notes", new { text = "Of somebody else" });
        foreach (var text in new[] { new string('n', 2001), " " })
        {
            var refused = await pharmacy.Owner.PostAsync($"{url}/notes", new { text });
            (refused.Code, refused.FieldError("text")).Should().Be(("COMMON.VALIDATION_FAILED", "PATIENTS.INVALID_NOTE"));
        }

        (await pharmacy.Owner.PostAsync($"{url}/notes", new { text = "Amends it", amendsNoteId = foreign.Id })).FieldError("amendsNoteId").Should().Be("PATIENTS.INVALID_NOTE");
        (await pharmacy.Owner.PostAsync($"{url}/notes", new { text = new string('n', 2000) })).Status.Should().Be(201);
        (await pharmacy.Owner.GetAsync($"/api/v1/patients/{Guid.NewGuid()}/notes")).Code.Should().Be("PATIENTS.NOT_FOUND");
    }
}
