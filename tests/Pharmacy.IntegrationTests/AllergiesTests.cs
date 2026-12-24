using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Patients.Infrastructure.Medical;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.2: allergies and the log of medical data access.</summary>
public sealed class AllergiesTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Reaction = "Skin rash zzsecret";

    private static object Latex(string? reaction = null) => new { substanceText = "Latex", reaction, severity = "Unknown", source = "PatientReported" };

    private static object Of(Guid ingredientId) => new { activeIngredientId = ingredientId, reaction = Reaction, severity = "Moderate", source = "PatientReported" };

    // When Catalog.Contracts is connected, create the ingredient through the catalog API here.
    private Guid Ingredient(string nameEn)
    {
        var id = Guid.CreateVersion7();
        ((TemporaryActiveIngredientLookup)pharmacy.Factory.Services.GetRequiredService<IActiveIngredientLookup>()).Add(pharmacy.OrganizationId, id, new ActiveIngredientName(nameEn, null));
        return id;
    }

    /// <summary>The URL of a new patient, who agreed to the storage of medical data unless told otherwise.</summary>
    private async Task<string> PatientAsync(bool consent = true)
    {
        var patient = await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = "Allergy Patient", mobilePhone = "01012345678" });
        var url = $"/api/v1/patients/{patient.Id}";
        if (consent)
        {
            (await pharmacy.Owner.PostAsync($"{url}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" })).Status.Should().Be(201);
        }

        return url;
    }

    private static Guid IdOf(string patientUrl) => Guid.Parse(patientUrl[^36..]);

    private Task<long> LogCountAsync(string patientUrl)
        => pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_access_logs WHERE patient_id = @p", ("p", IdOf(patientUrl)));

    private static async Task<string?> AllergyStatusAsync(TestUser user, string patientUrl)
        => (await user.GetAsync($"{patientUrl}/allergies"))["allergyStatus"].GetString();

    [Fact] // US-07-04-AC1, US-07-05-AC6, TS-07-024, TS-07-037 (audit)
    public async Task Record_an_ingredient_allergy()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var url = await PatientAsync();
        var amoxicillin = Ingredient("Amoxicillin");

        var created = await pharmacist.PostAsync($"{url}/allergies", Of(amoxicillin));

        created.Status.Should().Be(201, created.Text);
        created["status"].GetString().Should().Be("Active");
        created["substanceType"].GetString().Should().Be("Ingredient");
        created["ingredientNameEn"].GetString().Should().Be("Amoxicillin");
        created["recordedBy"].GetGuid().Should().Be(pharmacist.Id);
        var list = await pharmacist.GetAsync($"{url}/allergies");
        list["allergyStatus"].GetString().Should().Be("HasAllergies");
        list["items"][0].GetProperty("reaction").GetString().Should().Be(Reaction);

        var edited = await pharmacist.PutAsync($"{url}/allergies/{created.Id}", new { reaction = "Swelling zzsecret", severity = "Moderate", source = "PatientReported" }, created.ETag);
        edited["reaction"].GetString().Should().Be("Swelling zzsecret");
        var audits = await pharmacy.ScalarAsync<string>("SELECT string_agg(coalesce(before_json::text, '') || after_json::text, ' ' ORDER BY occurred_at) FROM platform.audit_logs WHERE entity_id = @e", ("e", created.Id));
        audits.Should().Contain("""["activeIngredientId", "reaction", "severity", "source"]""").And.Contain("""["reaction"]""").And.NotContain("zzsecret").And.NotContain("Moderate");
    }

    [Fact] // US-07-04-AC2, TS-07-025
    public async Task Record_a_free_text_allergy()
    {
        var created = await pharmacy.Owner.PostAsync($"{await PatientAsync()}/allergies", Latex());

        created.Status.Should().Be(201, created.Text);
        created["substanceType"].GetString().Should().Be("FreeText");
        created["substanceText"].GetString().Should().Be("Latex");
        created["activeIngredientId"].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact] // US-07-04-AC3, AC4 and the reactivation edge case, TS-07-026, TS-07-027
    public async Task One_active_allergy_per_known_ingredient()
    {
        var url = await PatientAsync();
        var ingredient = Ingredient("Ibuprofen");

        var parallel = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => pharmacy.Owner.PostAsync($"{url}/allergies", Of(ingredient))));
        parallel.Select(r => r.Status).Should().BeEquivalentTo([201, 409]);
        parallel.Single(r => r.Status == 409).Code.Should().Be("PATIENTS.DUPLICATE_ALLERGY");

        var first = parallel.Single(r => r.Status == 201).Id;
        await pharmacy.Owner.PostAsync($"{url}/allergies/{first}/status", new { status = "Inactive", reason = "Tolerated since" });
        (await pharmacy.Owner.PostAsync($"{url}/allergies", Of(ingredient))).Status.Should().Be(201);
        (await pharmacy.Owner.PostAsync($"{url}/allergies/{first}/status", new { status = "Active", reason = "Happened again" })).Code.Should().Be("PATIENTS.DUPLICATE_ALLERGY");

        var unknown = await pharmacy.Owner.PostAsync($"{url}/allergies", Of(Guid.NewGuid()));
        (unknown.Status, unknown.Code).Should().Be((422, "PATIENTS.INGREDIENT_NOT_FOUND"));
    }

    [Fact] // US-07-04-AC5, TS-07-028
    public async Task An_allergy_entered_in_error_stays_stored_and_no_longer_counts()
    {
        var url = await PatientAsync();
        var allergy = await pharmacy.Owner.PostAsync($"{url}/allergies", Latex());
        var status = $"{url}/allergies/{allergy.Id}/status";

        (await pharmacy.Owner.PostAsync(status, new { status = "EnteredInError" })).Text.Should().Contain("PATIENTS.REASON_REQUIRED");
        (await pharmacy.Owner.PostAsync(status, new { status = "Active", reason = "Same status" })).Code.Should().Be("PATIENTS.STATUS_UNCHANGED");
        var changed = await pharmacy.Owner.PostAsync(status, new { status = "EnteredInError", reason = "Recorded on wrong patient" });
        changed["status"].GetString().Should().Be("EnteredInError");
        changed["statusReason"].GetString().Should().Be("Recorded on wrong patient");

        var list = await pharmacy.Owner.GetAsync($"{url}/allergies");
        list["allergyStatus"].GetString().Should().Be("Unknown");
        list["items"].GetArrayLength().Should().Be(0);
        (await pharmacy.Owner.GetAsync($"{url}/allergies?includeInactive=true"))["items"].GetArrayLength().Should().Be(1);
        (await pharmacy.Owner.DeleteAsync($"{url}/allergies/{allergy.Id}")).Status.Should().Be(405);
    }

    [Fact] // US-07-04-AC6, TS-07-029
    public async Task No_known_allergies_only_without_active_allergies()
    {
        var url = await PatientAsync();
        (await pharmacy.Owner.PutAsync($"{url}/allergy-status", new { allergyStatus = "NoKnownAllergies" }))["allergyStatus"].GetString().Should().Be("NoKnownAllergies");
        (await AllergyStatusAsync(pharmacy.Owner, url)).Should().Be("NoKnownAllergies");

        await pharmacy.Owner.PostAsync($"{url}/allergies", Latex());
        var conflict = await pharmacy.Owner.PutAsync($"{url}/allergy-status", new { allergyStatus = "NoKnownAllergies" });
        (conflict.Status, conflict.Code).Should().Be((409, "PATIENTS.ALLERGY_STATUS_CONFLICT"));
        (await AllergyStatusAsync(pharmacy.Owner, url)).Should().Be("HasAllergies");
        (await pharmacy.Owner.PutAsync($"{url}/allergy-status", new { allergyStatus = "HasAllergies" })).Status.Should().Be(400);
    }

    [Fact] // US-07-04 error scenarios
    public async Task Invalid_input_state_and_versions()
    {
        var url = await PatientAsync();
        var both = await pharmacy.Owner.PostAsync($"{url}/allergies", new { activeIngredientId = Guid.NewGuid(), substanceText = "Latex", severity = "Bad", source = "Rumour", reaction = new string('r', 501) });
        both.Status.Should().Be(400);
        both["errors"].GetProperty("activeIngredientId")[0].GetString().Should().Be("PATIENTS.ALLERGY_SUBSTANCE_REQUIRED");
        foreach (var field in new[] { "severity", "source", "reaction" }) both["errors"].GetProperty(field)[0].GetString().Should().Be("PATIENTS.INVALID_ALLERGY_FIELD");
        (await pharmacy.Owner.PostAsync($"{url}/allergies", new { severity = "Mild", source = "Document" })).Text.Should().Contain("PATIENTS.ALLERGY_SUBSTANCE_REQUIRED");

        var allergy = await pharmacy.Owner.PostAsync($"{url}/allergies", Latex());
        var edit = new { severity = "Severe", source = "Document" };
        (await pharmacy.Owner.PutAsync($"{url}/allergies/{allergy.Id}", edit)).Status.Should().Be(428);
        (await pharmacy.Owner.PutAsync($"{url}/allergies/{allergy.Id}", edit, "\"1\"")).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await pharmacy.Owner.PutAsync($"{await PatientAsync()}/allergies/{allergy.Id}", edit, allergy.ETag)).Code.Should().Be("PATIENTS.NOT_FOUND", "the allergy belongs to another patient");

        await pharmacy.Owner.PostAsync($"{url}/deactivate", new { reason = "Moved abroad" });
        (await pharmacy.Owner.PostAsync($"{url}/allergies", Latex())).Code.Should().Be("PATIENTS.PATIENT_INACTIVE");
    }

    [Fact] // US-07-03-AC4 and its edge cases, TS-07-021
    public async Task Medical_changes_need_consent_while_the_setting_is_on()
    {
        var url = await PatientAsync(consent: false);
        var refused = await pharmacy.Owner.PostAsync($"{url}/allergies", Latex());
        (refused.Status, refused.Code).Should().Be((422, "PATIENTS.CONSENT_REQUIRED"));
        (await pharmacy.Owner.PutAsync($"{url}/allergy-status", new { allergyStatus = "NoKnownAllergies" })).Code.Should().Be("PATIENTS.CONSENT_REQUIRED");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_allergies WHERE patient_id = @p", ("p", IdOf(url)))).Should().Be(0);

        await pharmacy.ExecuteAsync("INSERT INTO org.organization_settings (organization_id, key, value, version, updated_by) VALUES (@o, 'RequireConsentForMedicalData', 'false', 1, @u)", ("o", pharmacy.OrganizationId), ("u", pharmacy.OwnerId));
        try
        {
            (await pharmacy.Owner.PostAsync($"{url}/allergies", Latex())).Status.Should().Be(201);
        }
        finally
        {
            await pharmacy.ExecuteAsync("DELETE FROM org.organization_settings WHERE key = 'RequireConsentForMedicalData'");
        }

        // After a withdrawal the stored allergies stay (BR-07-007).
        var withdrawn = await PatientAsync();
        await pharmacy.Owner.PostAsync($"{withdrawn}/allergies", Latex());
        await pharmacy.Owner.PostAsync($"{withdrawn}/consents", new { purpose = "MedicalDataStorage", status = "Withdrawn", method = "Verbal" });
        (await AllergyStatusAsync(pharmacy.Owner, withdrawn)).Should().Be("HasAllergies");
        (await pharmacy.Owner.PostAsync($"{withdrawn}/allergies", Latex())).Code.Should().Be("PATIENTS.CONSENT_REQUIRED");
    }

    [Fact] // US-07-04-AC7, US-07-05-AC1, AC3, TS-07-030, TS-07-032, TS-07-034: one row per answer with medical data, none otherwise
    public async Task Every_answer_with_medical_data_is_logged_once()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var url = await PatientAsync();
        long expected = 0;
        async Task<ApiResponse> LoggedAsync(Task<ApiResponse> call, int rows, int status)
        {
            var response = await call;
            response.Status.Should().Be(status, response.Text);
            (await LogCountAsync(url)).Should().Be(expected += rows);
            return response;
        }

        var allergy = await LoggedAsync(pharmacist.PostAsync($"{url}/allergies", Latex()), 1, 201);
        await LoggedAsync(pharmacist.PutAsync($"{url}/allergies/{allergy.Id}", new { severity = "Mild", source = "Document" }, allergy.ETag), 1, 200);
        await LoggedAsync(pharmacist.PostAsync($"{url}/allergies/{allergy.Id}/status", new { status = "EnteredInError", reason = "Wrong patient" }), 1, 200);
        await LoggedAsync(pharmacist.PutAsync($"{url}/allergy-status", new { allergyStatus = "NoKnownAllergies" }), 1, 200);
        await LoggedAsync(pharmacist.PostAsync($"{url}/allergies", new { }), 0, 400);
        await LoggedAsync(pharmacist.PostAsync($"{url}/allergies", Of(Guid.NewGuid())), 0, 422);
        await LoggedAsync(pharmacist.GetAsync($"/api/v1/patients/{Guid.NewGuid()}/allergies"), 0, 404);
        await LoggedAsync(pharmacist.GetAsync(url), 0, 200);
        await LoggedAsync(pharmacist.GetAsync($"{url}/consents"), 0, 200);
        await LoggedAsync(pharmacist.GetAsync($"{url}/allergies"), 1, 200);

        var row = await pharmacy.ScalarAsync<string>("""
            SELECT concat_ws('|', user_id, organization_id, branch_id, access_type, array_to_string(data_categories, ','), endpoint, trace_id <> '', occurred_at > now() - interval '1 minute')
            FROM patients.patient_access_logs WHERE patient_id = @p ORDER BY seq DESC LIMIT 1
            """, ("p", IdOf(url)));
        row.Should().Be($"{pharmacist.Id}|{pharmacy.OrganizationId}|{pharmacy.BranchId}|View|AllergyStatus,Allergies|GET /api/v1/patients/{{patientId:guid}}/allergies|t|t");
        (await pharmacy.AuditCountAsync("PATIENTS.MEDICAL_DATA_READ", IdOf(url))).Should().Be(expected);

        // A user of the whole organization without a branch header has no branch context.
        await pharmacy.Owner.GetAsync($"{url}/allergies");
        (await pharmacy.ScalarAsync<bool>("SELECT branch_id IS NULL FROM patients.patient_access_logs WHERE patient_id = @p ORDER BY seq DESC LIMIT 1", ("p", IdOf(url)))).Should().BeTrue();
    }

    [Fact] // US-07-05-AC2, TS-07-033
    public async Task Without_a_log_entry_no_medical_data_is_returned_or_changed()
    {
        var url = await PatientAsync();
        var allergy = await pharmacy.Owner.PostAsync($"{url}/allergies", Latex(Reaction));
        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            foreach (var response in new[]
            {
                await pharmacy.Owner.GetAsync($"{url}/allergies"),
                await pharmacy.Owner.PostAsync($"{url}/allergies", Latex(Reaction)),
                await pharmacy.Owner.PutAsync($"{url}/allergies/{allergy.Id}", new { reaction = Reaction, severity = "Severe", source = "Document" }, allergy.ETag),
            })
            {
                (response.Status, response.Code).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE"));
                response.Text.Should().NotContain("Latex").And.NotContain("zzsecret").And.NotContain("HasAllergies");
            }
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }

        var items = (await pharmacy.Owner.GetAsync($"{url}/allergies"))["items"];
        items.GetArrayLength().Should().Be(1, "the refused changes were rolled back");
        items[0].GetProperty("severity").GetString().Should().Be("Unknown");
    }

    [Fact] // US-07-05-AC4, TS-07-035
    public async Task Review_the_access_log()
    {
        var url = await PatientAsync();
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        await pharmacy.ExecuteAsync("""
            INSERT INTO patients.patient_access_logs (id, organization_id, patient_id, user_id, user_name, branch_id, access_type, data_categories, endpoint, trace_id, occurred_at)
            SELECT gen_random_uuid(), @o, @p, @u, 'Old', @b, 'View', ARRAY[CASE WHEN n % 2 = 0 THEN 'Allergies' ELSE 'Notes' END], 'e' || n, 't', now() - interval '400 days' FROM generate_series(1, 119) n
            """, ("o", pharmacy.OrganizationId), ("p", IdOf(url)), ("u", pharmacist.Id), ("b", pharmacy.BranchId));
        await pharmacist.GetAsync($"{url}/allergies");

        var first = await pharmacy.Owner.GetAsync($"{url}/access-logs?limit=50&category=Allergies");
        first.Status.Should().Be(200, first.Text);
        first["items"].GetArrayLength().Should().Be(50);
        var newest = first["items"][0];
        newest.GetProperty("userName").GetString().Should().Be("Test PHARMACIST");
        newest.GetProperty("branchName").GetString().Should().Be("الفرع الرئيسي");
        newest.GetProperty("dataCategories").EnumerateArray().Select(c => c.GetString()).Should().Equal("AllergyStatus", "Allergies");
        first["items"][1].GetProperty("endpoint").GetString().Should().Be("e118");

        var second = await pharmacy.Owner.GetAsync($"{url}/access-logs?limit=50&category=Allergies&cursor={first["nextCursor"].GetString()}");
        second["items"].GetArrayLength().Should().Be(10);
        second["items"][0].GetProperty("endpoint").GetString().Should().Be("e20");
        second["nextCursor"].ValueKind.Should().Be(JsonValueKind.Null);

        var recent = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        (await pharmacy.Owner.GetAsync($"{url}/access-logs?from={recent}&userId={pharmacist.Id}"))["items"].GetArrayLength().Should().Be(1);
        (await pharmacy.Owner.GetAsync($"{url}/access-logs?userId={pharmacy.OwnerId}"))["items"].GetArrayLength().Should().Be(0);
        (await pharmacy.AuditCountAsync("PATIENTS.ACCESS_LOG_VIEWED", IdOf(url))).Should().Be(4);
        foreach (var query in new[] { "limit=101", "category=Secrets", "cursor=x", "from=2020-01-01", "from=2026-02-01&to=2026-01-01" })
        {
            (await pharmacy.Owner.GetAsync($"{url}/access-logs?{query}")).Code.Should().Be("COMMON.VALIDATION_FAILED", query);
        }

        (await pharmacy.Owner.GetAsync($"/api/v1/patients/{Guid.NewGuid()}/access-logs")).Code.Should().Be("PATIENTS.NOT_FOUND");
    }

    [Fact] // US-07-05-AC5, TS-07-036
    public async Task The_access_log_can_only_grow()
    {
        await pharmacy.Owner.GetAsync($"{await PatientAsync()}/allergies");
        foreach (var sql in new[] { "UPDATE patients.patient_access_logs SET user_name = 'x'", "DELETE FROM patients.patient_access_logs", "TRUNCATE patients.patient_access_logs" })
        {
            await pharmacy.Invoking(p => p.ExecuteAsync(sql)).Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
        }
    }

    [Fact] // US-07-04-AC8, US-07-05-AC7, TS-07-031, TS-07-038
    public async Task Permissions()
    {
        var url = await PatientAsync();
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var denied = await cashier.GetAsync($"{url}/allergies");
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await LogCountAsync(url)).Should().Be(0);
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        (await manager.PostAsync($"{url}/allergies", Latex())).Status.Should().Be(403, "a manager reads medical data but does not change it");
        (await (await pharmacy.UserAsync(SystemRoles.Pharmacist)).GetAsync($"{url}/access-logs")).Status.Should().Be(403);
    }
}
