using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.4: registration of prescriptions and their items (US-08-01, US-08-03, US-08-04).</summary>
public sealed class PrescriptionsTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private string Url(ApiResponse prescription) => $"{pharmacy.Prescriptions()}/{prescription.Id}";

    private Task<ApiResponse> GetAsync(ApiResponse prescription) => pharmacy.Owner.GetAsync(Url(prescription));

    [Fact] // US-08-03-AC1, TS-08-010
    public async Task Register_a_draft()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var today = PrescriptionData.Today;
        var created = await pharmacist.RegisterAsync(new { prescriptionDate = today.AddDays(-4), notes = " Fasting " });

        created.Status.Should().Be(201, created.Text);
        created["status"].GetString().Should().Be("Draft");
        created["number"].GetString().Should().MatchRegex($@"^CAI01-RX-{today.Year}-\d{{6}}$");
        created["validityDays"].GetInt32().Should().Be(30);
        created["expiresOn"].GetString().Should().Be(today.AddDays(26).Iso());
        created["notes"].GetString().Should().Be("Fasting");
        created.ETag.Should().NotBeNull();
        var history = created["history"].EnumerateArray().Single();
        history.IsNull("fromStatus").Should().BeTrue();
        (history.Text("toStatus"), history.Text("changedByName")).Should().Be(("Draft", "Test PHARMACIST"));
        (await pharmacy.AuditCountAsync("PRESCRIPTIONS.CREATED", created.Id)).Should().Be(1);
    }

    [Fact] // US-08-03-AC2, TS-08-011
    public async Task A_new_prescriber_is_registered_with_the_prescription_or_not_at_all()
    {
        var created = await pharmacy.PrescriptionAsync(new { prescriber = new { fullName = "Dr. Mona Adel", phone = "0223456789" } });
        created["prescriberNameSnapshot"].GetString().Should().Be("Dr. Mona Adel");
        (await pharmacy.ScalarAsync<string>("SELECT full_name FROM prescriptions.prescribers WHERE id = @id", ("id", created["prescriberId"].GetGuid()))).Should().Be("Dr. Mona Adel");

        await pharmacy.Owner.RegisterAsync(new { prescriber = new { fullName = "Dr. Rolled Back" }, items = new[] { PrescriptionData.Item(Guid.NewGuid()) } });
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescribers WHERE full_name = 'Dr. Rolled Back'")).Should().Be(0);
    }

    [Theory] // US-08-03-AC3, TS-08-012
    [InlineData(1, "PRESCRIPTIONS.DATE_IN_FUTURE")]
    [InlineData(-30, null)]
    [InlineData(-31, "PRESCRIPTIONS.ALREADY_EXPIRED")]
    public async Task The_date_must_be_valid_today(int days, string? code)
    {
        const string LastNumber = "SELECT COALESCE(sum(last_value), 0) FROM org.document_sequences WHERE doc_type = 'RX'";
        var before = await pharmacy.ScalarAsync<long>(LastNumber);
        var response = await pharmacy.Owner.RegisterAsync(new { prescriptionDate = PrescriptionData.Today.AddDays(days) });

        response.Code.Should().Be(code);
        response.Status.Should().Be(code is null ? 201 : 422);
        (await pharmacy.ScalarAsync<long>(LastNumber)).Should().Be(before + (code is null ? 1 : 0), "a refused prescription uses no number");
    }

    [Fact] // US-08-03 validation, US-08-03-AC7 (unknown patient)
    public async Task Invalid_registrations_report_every_field()
    {
        var response = await pharmacy.Owner.RegisterAsync(new
        {
            prescriber = new { fullName = " " },
            prescriptionDate = (string?)null,
            notes = new string('n', 1001),
            items = new object?[] { new { freeTextMedicineName = "Augmentin", prescribedQuantity = 1, prescribedUnit = "Pack" }, new { route = "Magic", prescribedQuantity = 0 }, null },
        });
        response.FieldError("prescriber.fullName").Should().Be("PRESCRIPTIONS.PRESCRIBER_NAME_REQUIRED");
        response.FieldError("prescriptionDate").Should().Be("COMMON.REQUIRED");
        response.FieldError("notes").Should().Be("PRESCRIPTIONS.FIELD_TOO_LONG");
        response.FieldError("items[0].prescribedQuantity").Should().BeNull();
        response.FieldError("items[2].medicineId").Should().Be("PRESCRIPTIONS.ITEM_MEDICINE_XOR_TEXT", "an empty entry is an item without values");
        response.FieldError("items[1].medicineId").Should().Be("PRESCRIPTIONS.ITEM_MEDICINE_XOR_TEXT");
        response.FieldError("items[1].route").Should().Be("PRESCRIPTIONS.ROUTE_INVALID");
        response.FieldError("items[1].prescribedQuantity").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");
        response.FieldError("items[1].prescribedUnit").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");

        (await pharmacy.Owner.RegisterAsync(new { prescriber = (object?)null })).FieldError("prescriberId").Should().Be("COMMON.REQUIRED");
        (await pharmacy.Owner.RegisterAsync(new { prescriberId = Guid.NewGuid() })).FieldError("prescriber").Should().Be("PRESCRIPTIONS.PRESCRIBER_INVALID");
        (await pharmacy.Owner.RegisterAsync(new { patientId = Guid.NewGuid() })).Code.Should().Be("PRESCRIPTIONS.PATIENT_INVALID");
        var inactive = await pharmacy.PatientAsync();
        await pharmacy.Owner.PostAsync($"/api/v1/patients/{inactive}/deactivate", new { reason = "Moved abroad" });
        (await pharmacy.Owner.RegisterAsync(new { patientId = inactive })).Code.Should().Be("PRESCRIPTIONS.PATIENT_INVALID");
    }

    [Fact] // US-08-03 edge case: a retry gives the same prescription and uses no second number
    public async Task A_repeated_registration_is_stored_once()
    {
        var key = Guid.NewGuid();
        var patient = await pharmacy.PatientAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => pharmacy.Owner.RegisterAsync(new { patientId = patient }, key: key)));

        responses.Should().OnlyContain(r => r.Status == 201);
        responses.Select(r => r["number"].GetString()).Distinct().Should().HaveCount(1);
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(3, "every answer shows the prescription");
        (await pharmacy.ScalarAsync<string>("SELECT response::text FROM platform.idempotency_records WHERE key = @k", ("k", key))).Should().Be($$"""{"id": "{{responses[0].Id}}"}""");
        (await pharmacy.Owner.PostAsync(pharmacy.Prescriptions(), new { })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
    }

    [Fact] // SPEC-08 §3, owner decision 2026-12-24
    public async Task A_cashier_registers_and_submits_but_cannot_decide()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var prescription = await cashier.RegisterAsync(new { items = new[] { PrescriptionData.Item(await pharmacy.MedicineIdAsync()) } });
        prescription.Status.Should().Be(201, prescription.Text);

        var submitted = await cashier.PostAsync($"{Url(prescription)}/submit", null, prescription.ETag);
        submitted.Status.Should().Be(200, submitted.Text);
        (await cashier.PostAsync($"{Url(prescription)}/verify", new { }, submitted.ETag)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await cashier.PostAsync($"{Url(prescription)}/cancel", new { reason = "Not mine to decide" }, submitted.ETag)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        await pharmacy.SetStatusAsync(prescription.Id, "Verified");
        var edited = await cashier.PatchAsync(Url(prescription), new { notes = "Changed later" }, (await GetAsync(prescription)).ETag);
        edited["status"].GetString().Should().Be("PendingVerification", "a pharmacist has to look at it again");
    }

    [Fact] // US-08-03-AC4, AC5, TS-08-013
    public async Task An_edited_verified_prescription_has_to_be_verified_again()
    {
        var prescription = await pharmacy.PrescriptionAsync();
        await pharmacy.SetStatusAsync(prescription.Id, "Verified");
        var etag = (await GetAsync(prescription)).ETag;

        (await pharmacy.Owner.PatchAsync(Url(prescription), new { notes = "New" })).Status.Should().Be(428);
        (await pharmacy.Owner.PatchAsync(Url(prescription), new { notes = "New" }, prescription.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        var edited = await pharmacy.Owner.PatchAsync(Url(prescription), new { notes = "New" }, etag);
        edited.Status.Should().Be(200, edited.Text);
        edited["status"].GetString().Should().Be("PendingVerification");
        edited["notes"].GetString().Should().Be("New");
        (edited.Body.IsNull("verifiedBy"), edited.Body.IsNull("verifiedAt")).Should().Be((true, true));
        var last = edited["history"].EnumerateArray().Last();
        (last.Text("fromStatus"), last.Text("toStatus"), last.Text("reason")).Should().Be(("Verified", "PendingVerification", "Edited after verification"));
        (await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.UPDATED' AND entity_id = @e", ("e", prescription.Id)))
            .Should().Contain("notes").And.NotContain("New");

        foreach (var (status, code) in new[] { ("PartiallyDispensed", "PRESCRIPTIONS.IMMUTABLE_AFTER_DISPENSING"), ("Cancelled", "PRESCRIPTIONS.INVALID_STATUS_TRANSITION") })
        {
            await pharmacy.SetStatusAsync(prescription.Id, status);
            var refused = await pharmacy.Owner.PatchAsync(Url(prescription), new { notes = "Again" }, (await GetAsync(prescription)).ETag);
            (refused.Status, refused.Code).Should().Be((409, code));
        }

        (await GetAsync(prescription))["notes"].GetString().Should().Be("New");
    }

    [Fact] // FR-08-006, FR-08-007
    public async Task Edit_the_header()
    {
        var prescription = await pharmacy.PrescriptionAsync(new { notes = "Keep" });
        var patient = await pharmacy.PatientAsync("Edit Patient");
        var date = PrescriptionData.Today.AddDays(-10);
        var edited = await pharmacy.Owner.PatchAsync(Url(prescription), new { patientId = patient, prescriptionDate = date }, prescription.ETag);

        edited["patientName"].GetString().Should().Be("Edit Patient");
        edited["expiresOn"].GetString().Should().Be(date.AddDays(30).Iso());
        (edited["status"].GetString(), edited["notes"].GetString()).Should().Be(("Draft", "Keep"));
        edited["history"].GetArrayLength().Should().Be(1);
        (await pharmacy.Owner.PatchAsync(Url(prescription), new { prescriptionDate = PrescriptionData.Today.AddDays(1) }, edited.ETag)).Code.Should().Be("PRESCRIPTIONS.DATE_IN_FUTURE");
        (await pharmacy.Owner.PatchAsync(Url(prescription), new { prescriberId = Guid.NewGuid() }, edited.ETag)).Code.Should().Be("PRESCRIPTIONS.PRESCRIBER_INVALID");
        (await pharmacy.Owner.PatchAsync(Url(prescription), new { prescriberId = (Guid?)null }, edited.ETag)).FieldError("prescriberId").Should().Be("COMMON.REQUIRED");
        (await pharmacy.Owner.PatchAsync(Url(prescription), new { status = "Expired" }, edited.ETag)).FieldError("status").Should().Be("PRESCRIPTIONS.FIELD_READ_ONLY"); // US-08-11-AC5, TS-08-062
    }

    [Fact] // US-08-01-AC1, AC2, AC3, TS-08-001, TS-08-002, TS-08-003
    public async Task Validity_is_a_setting_that_applies_to_new_prescriptions_only()
    {
        const string settings = "/api/v1/settings/organization";
        async Task<ApiResponse> SetAsync(string key, object value) => await pharmacy.Owner.PatchAsync(settings, new { values = new Dictionary<string, object> { [key] = value } }, (await pharmacy.Owner.GetAsync(settings)).ETag);
        var defaults = (await pharmacy.Owner.GetAsync(settings))["items"].EnumerateArray().ToDictionary(i => i.Text("key")!, i => i.GetProperty("value").ToString());
        (defaults["PrescriptionValidityDays"], defaults["PrescriptionAttachmentMaxSizeMb"], defaults["PrescriptionAttachmentMaxCount"], defaults["RequireAttachmentForVerification"]).Should().Be(("30", "10", "10", "False"));
        foreach (var (key, value, valid) in new[]
        {
            ("PrescriptionValidityDays", 0, false), ("PrescriptionValidityDays", 1, true), ("PrescriptionValidityDays", 365, true), ("PrescriptionValidityDays", 366, false),
            ("PrescriptionAttachmentMaxSizeMb", 0, false), ("PrescriptionAttachmentMaxSizeMb", 20, true), ("PrescriptionAttachmentMaxSizeMb", 21, false),
            ("PrescriptionAttachmentMaxCount", 0, false), ("PrescriptionAttachmentMaxCount", 20, true), ("PrescriptionAttachmentMaxCount", 21, false),
        })
        {
            (await SetAsync(key, value)).Status.Should().Be(valid ? 200 : 400, $"{key} = {value}");
        }

        await pharmacy.ExecuteAsync("DELETE FROM org.organization_settings");
        var old = await pharmacy.PrescriptionAsync();
        try
        {
            (await SetAsync("PrescriptionValidityDays", 14)).Status.Should().Be(200);
            (await pharmacy.PrescriptionAsync())["validityDays"].GetInt32().Should().Be(14);
            (await GetAsync(old))["validityDays"].GetInt32().Should().Be(30);
        }
        finally
        {
            await pharmacy.ExecuteAsync("DELETE FROM org.organization_settings");
        }
    }

    [Fact] // US-08-04-AC1, AC2, TS-08-016, TS-08-017
    public async Task Add_catalog_and_free_text_items()
    {
        var medicine = await pharmacy.MedicineIdAsync(packSize: 20);
        var prescription = await pharmacy.PrescriptionAsync();
        var item = await pharmacy.Owner.PostAsync($"{Url(prescription)}/items",
            new { medicineId = medicine, dosage = "500 mg", frequency = "every 8 hours", durationDays = 7, route = "Oral", instructions = "after meals", prescribedQuantity = 2, prescribedUnit = "Pack" }, prescription.ETag);

        item.Status.Should().Be(201, item.Text);
        (item["prescribedQuantityBaseUnits"].GetInt32(), item["dispensedQuantityBaseUnits"].GetInt32(), item["remainingQuantityBaseUnits"].GetInt32()).Should().Be((40, 0, 40));
        (item["lineNo"].GetInt32(), item["isResolved"].GetBoolean(), item["medicineNameEn"].GetString()).Should().Be((1, true, item["medicineNameEn"].GetString()));
        item["medicineNameEn"].GetString().Should().StartWith("Medicine");

        (await pharmacy.Owner.PostAsync($"{Url(prescription)}/items", PrescriptionData.Item(medicine), prescription.ETag)).Status.Should().Be(412, "the first item renewed the ETag");
        var text = await pharmacy.Owner.PostAsync($"{Url(prescription)}/items", new { freeTextMedicineName = "Augmentin 1g", prescribedQuantity = 1, prescribedUnit = "Pack" }, item.ETag);
        text.Status.Should().Be(201, text.Text);
        (text.Body.IsNull("medicineId"), text.Body.IsNull("prescribedQuantityBaseUnits"), text.Body.IsNull("remainingQuantityBaseUnits"), text["isResolved"].GetBoolean()).Should().Be((true, true, true, false));
        var detail = await GetAsync(prescription);
        detail.ETag.Should().Be(text.ETag);
        detail["items"].EnumerateArray().Select(i => i.GetProperty("isResolved").GetBoolean()).Should().Equal(true, false);
    }

    [Fact] // US-08-04-AC3, AC4, AC6, TS-08-018, TS-08-019, TS-08-020
    public async Task Invalid_items_are_refused()
    {
        var medicine = await pharmacy.MedicineAsync(new { prescriptionClass = "OTC" });
        var prescription = await pharmacy.PrescriptionAsync();
        Task<ApiResponse> AddAsync(object body) => pharmacy.Owner.PostAsync($"{Url(prescription)}/items", body, prescription.ETag);

        (await AddAsync(new { medicineId = medicine.Id, freeTextMedicineName = "Both", prescribedQuantity = 1, prescribedUnit = "Pack" })).FieldError("medicineId").Should().Be("PRESCRIPTIONS.ITEM_MEDICINE_XOR_TEXT");
        (await AddAsync(new { prescribedQuantity = 1, prescribedUnit = "Pack" })).FieldError("medicineId").Should().Be("PRESCRIPTIONS.ITEM_MEDICINE_XOR_TEXT");
        (await AddAsync(PrescriptionData.Item(medicine.Id, 0))).FieldError("prescribedQuantity").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");
        (await AddAsync(PrescriptionData.Item(medicine.Id, 10000))).FieldError("prescribedQuantity").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");
        (await AddAsync(PrescriptionData.Item(medicine.Id, 1, "Box"))).FieldError("prescribedUnit").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");
        var tooLong = await AddAsync(new { freeTextMedicineName = "x", dosage = new string('d', 101), frequency = new string('f', 101), durationDays = 366, instructions = new string('i', 501), prescribedQuantity = 1, prescribedUnit = "Pack" });
        foreach (var field in new[] { "freeTextMedicineName", "dosage", "frequency", "instructions" }) tooLong.FieldError(field).Should().Be("PRESCRIPTIONS.FIELD_TOO_LONG");
        tooLong.FieldError("durationDays").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");

        var unknown = await AddAsync(PrescriptionData.Item(Guid.NewGuid()));
        (unknown.Status, unknown.Code).Should().Be((422, "PRESCRIPTIONS.MEDICINE_INVALID"));
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @id", ("id", medicine.Id));
        (await AddAsync(PrescriptionData.Item(medicine.Id))).Code.Should().Be("PRESCRIPTIONS.MEDICINE_INVALID");

        var active = await pharmacy.MedicineIdAsync();
        var full = await pharmacy.PrescriptionAsync(new { items = Enumerable.Repeat(PrescriptionData.Item(active), 30) });
        full["items"].EnumerateArray().Select(i => i.GetProperty("lineNo").GetInt32()).Should().Equal(Enumerable.Range(1, 30));
        var oneMore = await pharmacy.Owner.PostAsync($"{Url(full)}/items", PrescriptionData.Item(active), full.ETag);
        (oneMore.Status, oneMore.Code).Should().Be((422, "PRESCRIPTIONS.ITEM_LIMIT_REACHED"));
        (await pharmacy.Owner.RegisterAsync(new { items = Enumerable.Repeat(PrescriptionData.Item(active), 31) })).Code.Should().Be("PRESCRIPTIONS.ITEM_LIMIT_REACHED");
    }

    [Fact] // US-08-04-AC5, AC7, TS-08-020, TS-08-021
    public async Task Edit_and_remove_an_item()
    {
        var medicine = await pharmacy.MedicineIdAsync(packSize: 10);
        var prescription = await pharmacy.PrescriptionAsync(new { items = new[] { PrescriptionData.Item(medicine), PrescriptionData.Item(medicine) } });
        await pharmacy.SetStatusAsync(prescription.Id, "Verified");
        var before = await GetAsync(prescription);
        var item = $"{Url(prescription)}/items/{before["items"][0].GetProperty("id").GetGuid()}";

        var edited = await pharmacy.Owner.PatchAsync(item, new { prescribedQuantity = 15, prescribedUnit = "BaseUnit", dosage = "zzsecret" }, before.ETag);
        edited.Status.Should().Be(200, edited.Text);
        (edited["remainingQuantityBaseUnits"].GetInt32(), edited["medicineId"].GetGuid()).Should().Be((15, medicine));
        (await pharmacy.Owner.PatchAsync(item, new { medicineId = (Guid?)null }, edited.ETag)).FieldError("medicineId").Should().Be("PRESCRIPTIONS.ITEM_MEDICINE_XOR_TEXT");
        (await pharmacy.Owner.PatchAsync(item, new { dispensedQuantityBaseUnits = 5 }, edited.ETag)).FieldError("dispensedQuantityBaseUnits").Should().Be("PRESCRIPTIONS.FIELD_READ_ONLY");
        (await GetAsync(prescription))["status"].GetString().Should().Be("PendingVerification", "an edit takes the verification back");

        var removed = await pharmacy.Owner.DeleteAsync(item, edited.ETag);
        removed["isRemoved"].GetBoolean().Should().BeTrue();
        var after = await GetAsync(prescription);
        after["items"].GetArrayLength().Should().Be(1);
        after["removedItems"].GetArrayLength().Should().Be(1);
        (await pharmacy.Owner.DeleteAsync(item, after.ETag)).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        var added = await pharmacy.Owner.PostAsync($"{Url(prescription)}/items", PrescriptionData.Item(medicine), after.ETag);
        added["lineNo"].GetInt32().Should().Be(3, "line numbers are not used again");
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(after_json::text, ' ') FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.UPDATED' AND entity_id = @e", ("e", prescription.Id)))
            .Should().Contain("isRemoved").And.Contain("dosage").And.NotContain("zzsecret");

        await pharmacy.SetStatusAsync(prescription.Id, "PartiallyDispensed");
        var refused = await pharmacy.Owner.PatchAsync($"{Url(prescription)}/items/{added.Id}", new { prescribedQuantity = 1 }, (await GetAsync(prescription)).ETag);
        (refused.Status, refused.Code).Should().Be((409, "PRESCRIPTIONS.IMMUTABLE_AFTER_DISPENSING"));
    }

    [Fact] // US-08-03, NFR-08-003 groundwork: changes of one prescription run one after the other
    public async Task Of_parallel_changes_with_one_etag_only_one_succeeds()
    {
        var medicine = await pharmacy.MedicineIdAsync();
        var prescription = await pharmacy.PrescriptionAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync($"{Url(prescription)}/items", PrescriptionData.Item(medicine), prescription.ETag)));

        responses.Select(r => r.Status).Should().BeEquivalentTo([201, 412, 412, 412, 412]);
        (await GetAsync(prescription))["items"].GetArrayLength().Should().Be(1);
    }

    [Fact] // BR-08-020, FR-10-007, SPEC-08 §11.2
    public async Task Every_answer_with_a_patients_prescription_is_logged_or_refused()
    {
        var patient = await pharmacy.PatientAsync();
        var medicine = await pharmacy.MedicineIdAsync();
        var prescription = await pharmacy.PrescriptionAsync(new { patientId = patient, notes = "zzsecret" });
        var item = await pharmacy.Owner.PostAsync($"{Url(prescription)}/items", PrescriptionData.Item(medicine), prescription.ETag);
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(2);
        (await GetAsync(prescription)).Status.Should().Be(200);
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(3);
        (await pharmacy.ScalarAsync<string>("SELECT concat_ws('|', user_id, branch_id, endpoint) FROM patients.patient_access_logs WHERE patient_id = @p ORDER BY seq DESC LIMIT 1", ("p", patient)))
            .Should().Be($"{pharmacy.OwnerId}|{pharmacy.BranchId}|GET /api/v1/branches/{{branchId}}/prescriptions/{{prescriptionId:guid}}");

        (await pharmacy.Owner.GetAsync($"{pharmacy.Prescriptions(pharmacy.OtherBranchId)}/{prescription.Id}")).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND"); // US-08-09-AC6
        (await pharmacy.AccessLogCountAsync(patient)).Should().Be(3);

        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            foreach (var response in new[] { await GetAsync(prescription), await pharmacy.Owner.PatchAsync(Url(prescription), new { notes = "changed" }, item.ETag) })
            {
                (response.Status, response.Code).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE"));
                response.Text.Should().NotContain("zzsecret");
            }
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }

        (await GetAsync(prescription))["notes"].GetString().Should().Be("zzsecret", "the refused change was rolled back");
    }
}
