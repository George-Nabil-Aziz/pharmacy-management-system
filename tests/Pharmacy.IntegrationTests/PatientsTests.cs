using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.IntegrationTests;

/// <summary>T-6.1: patient profiles, search and consents.</summary>
public sealed class PatientsTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/patients";

    private async Task<ApiResponse> CreateAsync(string name, string phone, object? more = null)
    {
        var body = JsonSerializer.SerializeToNode(more ?? new { })!.AsObject();
        body["fullName"] = name;
        body["mobilePhone"] = phone;
        body["confirmNotDuplicate"] = true; // the warning has its own tests
        var response = await pharmacy.Owner.PostAsync(Url, body);
        response.Status.Should().Be(201, response.Text);
        return response;
    }

    private static string NewPhone() => $"010{Random.Shared.Next(10_000_000, 99_999_999)}";

    private static string?[] Errors(ApiResponse response, string field)
        => [.. response["errors"].GetProperty(field).EnumerateArray().Select(e => e.GetString())];

    private static Guid[] Ids(ApiResponse page) => [.. page["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];

    [Fact] // US-07-01-AC1, TS-07-002
    public async Task Create_patient_with_normalized_phone_and_unique_code()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);

        var created = await pharmacist.PostAsync(Url, new { fullName = "منى عبد الله", mobilePhone = "0101 234-5678" });

        created.Status.Should().Be(201, created.Text);
        created.ETag.Should().NotBeNull();
        created["mobilePhone"].GetString().Should().Be("+201012345678");
        created["patientCode"].GetString().Should().MatchRegex(@"^PAT-\d{6}$");
        created["status"].GetString().Should().Be("Active");
        created["allergyStatus"].GetString().Should().Be("Unknown");

        var codes = (await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => CreateAsync("Parallel", "01012345678")))).Select(r => r["patientCode"].GetString()!).Order(StringComparer.Ordinal).ToList();
        codes.Should().OnlyHaveUniqueItems();
        (int.Parse(codes[^1][4..], System.Globalization.CultureInfo.InvariantCulture) - int.Parse(codes[0][4..], System.Globalization.CultureInfo.InvariantCulture)).Should().Be(19, "the codes are sequential");
    }

    [Fact] // US-07-01-AC2
    public async Task Approximate_age_is_stored_as_the_year_of_birth()
    {
        var year = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")).Year;

        var patient = await CreateAsync("Old Patient", NewPhone(), new { approximateAgeYears = 60 });

        patient["birthYear"].GetInt32().Should().Be(year - 60);
        patient["birthDatePrecision"].GetString().Should().Be("YearOnly");
        patient["dateOfBirth"].ValueKind.Should().Be(JsonValueKind.Null);
        patient["ageYears"].GetInt32().Should().Be(60);
    }

    [Fact] // US-07-01-AC3, AC7, TS-07-007
    public async Task Invalid_fields_are_reported_and_use_no_patient_code()
    {
        var before = await CreateAsync("Before", NewPhone());

        var response = await pharmacy.Owner.PostAsync(Url, new { fullName = "Ali 2", mobilePhone = "0131234567", email = "x", addressLine = new string('a', 251), birthYear = 1990, approximateAgeYears = 30, gender = "X", nationalId = "29001011234567" });

        (response.Status, response.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        Errors(response, "fullName").Should().Equal("PATIENTS.INVALID_NAME");
        Errors(response, "mobilePhone").Should().Equal("PATIENTS.INVALID_PHONE");
        Errors(response, "email").Should().Equal("PATIENTS.INVALID_EMAIL");
        Errors(response, "addressLine").Should().Equal("PATIENTS.INVALID_ADDRESS");
        Errors(response, "birthYear").Should().Equal("PATIENTS.INVALID_BIRTH_DATE");
        Errors(response, "gender").Should().Equal("PATIENTS.INVALID_GENDER");
        Errors(response, "nationalId").Should().Equal("PATIENTS.NATIONAL_ID_DISABLED");
        response.Text.Should().NotContain("29001011234567");
        var after = await CreateAsync("After", NewPhone());
        string.CompareOrdinal(after["patientCode"].GetString(), before["patientCode"].GetString()).Should().Be(1, "the refused request must not use a code");
    }

    [Fact] // US-07-01-AC4, AC5, TS-07-004, TS-07-005
    public async Task Update_needs_the_current_etag_and_is_audited_without_values()
    {
        var phone = NewPhone();
        var patient = await CreateAsync("Nadia Fathy", phone, new { dateOfBirth = "1980-05-01" });
        var url = $"{Url}/{patient.Id}";
        var body = new { fullName = "Nadia Fathy", mobilePhone = phone, dateOfBirth = "1980-05-01", email = "nadia@example.eg", addressLine = "12 Tahrir St" };

        (await pharmacy.Owner.PutAsync(url, body)).Status.Should().Be(428);
        var updated = await pharmacy.Owner.PutAsync(url, body, patient.ETag);
        updated.Status.Should().Be(200, updated.Text);
        updated.ETag.Should().NotBe(patient.ETag);
        var stale = await pharmacy.Owner.PutAsync(url, new { fullName = "Other", mobilePhone = phone }, patient.ETag);
        (stale.Status, stale.Code).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));
        (await pharmacy.Owner.GetAsync(url))["fullName"].GetString().Should().Be("Nadia Fathy");

        var audit = await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE entity_id = @e AND action = 'PATIENTS.PROFILE_CHANGED' ORDER BY occurred_at DESC LIMIT 1", ("e", patient.Id));
        JsonSerializer.Deserialize<JsonElement>(audit).GetProperty("changedFields").EnumerateArray().Select(f => f.GetString()).Should().Equal("email", "addressLine");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE entity_id = @e AND (before_json::text || after_json::text) ~ 'example|Tahrir|Nadia'", ("e", patient.Id))).Should().Be(0);
    }

    [Fact] // US-07-01-AC6, TS-07-006
    public async Task Deactivate_reactivate_and_no_delete()
    {
        var patient = await CreateAsync("Moving Patient", NewPhone());
        var url = $"{Url}/{patient.Id}";

        Errors(await pharmacy.Owner.PostAsync($"{url}/deactivate", new { reason = "x" }), "reason").Should().Equal("PATIENTS.REASON_REQUIRED");
        (await pharmacy.Owner.PostAsync($"{url}/reactivate")).Code.Should().Be("PATIENTS.STATUS_UNCHANGED");
        (await pharmacy.Owner.PostAsync($"{url}/deactivate", new { reason = "Moved abroad" }))["status"].GetString().Should().Be("Inactive");
        (await pharmacy.Owner.PostAsync($"{url}/reactivate"))["status"].GetString().Should().Be("Active");
        (await pharmacy.AuditCountAsync("PATIENTS.PROFILE_CHANGED", patient.Id)).Should().Be(3);
        (await pharmacy.Owner.DeleteAsync(url)).Status.Should().Be(405);
    }

    [Theory] // US-07-01 error scenarios, BR-07-013
    [InlineData("Merged", "PATIENTS.PATIENT_MERGED")]
    [InlineData("Anonymized", "PATIENTS.PATIENT_ANONYMIZED")]
    public async Task A_merged_or_anonymized_patient_cannot_be_changed(string status, string code)
    {
        var patient = await CreateAsync("Final State", NewPhone());
        await pharmacy.SetPatientStatusAsync(patient.Id, status);
        var url = $"{Url}/{patient.Id}";

        foreach (var response in new[]
        {
            await pharmacy.Owner.PutAsync(url, new { fullName = "Final State", mobilePhone = NewPhone() }, patient.ETag),
            await pharmacy.Owner.PostAsync($"{url}/reactivate"),
            await pharmacy.Owner.PostAsync($"{url}/consents", new { purpose = "Notifications", status = "Granted", method = "Verbal" }),
        })
        {
            (response.Status, response.Code).Should().Be((422, code));
        }
    }

    [Fact] // US-07-01-AC8, US-07-02-AC8, US-07-03-AC6, TS-07-008, TS-07-016, TS-07-023 (roles)
    public async Task Permissions()
    {
        var patient = await CreateAsync("Protected", NewPhone());
        var inventory = await pharmacy.UserAsync(SystemRoles.Inventory);
        (await inventory.PostAsync(Url, new { fullName = "Protected", mobilePhone = NewPhone() })).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await (await pharmacy.UserAsync(SystemRoles.Accountant)).GetAsync($"{Url}?q=protected")).Status.Should().Be(403);
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await cashier.GetAsync($"{Url}/{patient.Id}")).Status.Should().Be(200);
        var consent = new { purpose = "Notifications", status = "Granted", method = "Verbal" };
        (await inventory.PostAsync($"{Url}/{patient.Id}/consents", consent)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await cashier.PostAsync($"{Url}/{patient.Id}/consents", consent)).Status.Should().Be(201, "cashiers register patients (owner decision of 2026-12-24)");
        (await cashier.GetAsync($"{Url}/{Guid.NewGuid()}")).Code.Should().Be("PATIENTS.NOT_FOUND");
    }

    [Fact] // US-07-02-AC1, AC2, TS-07-009, TS-07-010
    public async Task Search_by_full_phone_and_by_its_end()
    {
        var one = await CreateAsync("Father", "01298765432");
        var two = await CreateAsync("Son", "+201298765432");
        var other = await CreateAsync("Neighbour", "01298765431");
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        foreach (var phone in new[] { "00201298765432", "01298765432", "%2B201298765432", "٠١٢٩٨٧٦٥٤٣٢", "765432", "298765432" })
        {
            Ids(await cashier.GetAsync($"{Url}?phone={phone}")).Should().BeEquivalentTo([one.Id, two.Id], phone);
        }

        Ids(await cashier.GetAsync($"{Url}?phone=765431")).Should().Equal(other.Id);
        Ids(await cashier.GetAsync($"{Url}?phone=987654")).Should().BeEmpty("the digits must be at the end");
    }

    [Fact] // US-07-02-AC3, TS-07-011 (end to end; the folding table is in SearchTextTests)
    public async Task Search_by_arabic_name_in_any_order_and_spelling()
    {
        var patient = await CreateAsync("أحمد مُصطفى عليّ", NewPhone());
        var mixed = await CreateAsync("Mary O'Brien فاطمة", NewPhone());
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        foreach (var q in new[] { "احمد مصطفي", "مصطفى أَحمد", "مصط", "علي أح" })
        {
            Ids(await cashier.GetAsync($"{Url}?q={q}")).Should().Equal([patient.Id], q);
        }

        foreach (var q in new[] { "فاطمه mary", "o'brien", "BRI" })
        {
            Ids(await cashier.GetAsync($"{Url}?q={q}")).Should().Equal([mixed.Id], q);
        }

        Ids(await cashier.GetAsync($"{Url}?q=حمد")).Should().BeEmpty("a word must match from its beginning");
        (await cashier.GetAsync($"{Url}?q=' | :* %26 !x\\")).Status.Should().Be(400, "operators are not letters");
    }

    [Fact] // US-07-02-AC4, AC5, TS-07-012, TS-07-013
    public async Task Search_by_code_returns_only_masked_data()
    {
        var phone = NewPhone();
        var patient = await CreateAsync("Masked Patient", phone, new { email = "masked@example.eg", addressLine = "Giza", dateOfBirth = "1990-01-01", gender = "Female" });

        var found = await pharmacy.Owner.GetAsync($"{Url}?code={patient["patientCode"].GetString()!.ToLowerInvariant()}");

        found["totalCount"].GetInt32().Should().Be(1);
        var item = found["items"][0];
        item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "patientCode", "fullName", "maskedPhone", "ageYears", "status");
        item.GetProperty("maskedPhone").GetString().Should().Be("•••••••" + phone[^4..]);
        found.Text.Should().NotContain(phone[1..]);
    }

    [Theory] // US-07-02-AC6, TS-07-014
    [InlineData("?q=أ")]
    [InlineData("?phone=1234")]
    [InlineData("")]
    public async Task Short_search_terms_are_refused(string query)
    {
        var response = await pharmacy.Owner.GetAsync(Url + query);
        response.Status.Should().Be(400);
        response.Text.Should().Contain("PATIENTS.SEARCH_TERM_TOO_SHORT");
    }

    [Fact] // VR-07-009: PostgreSQL refuses words of more than 2,046 bytes
    public async Task A_search_term_longer_than_any_name_is_refused()
        => (await pharmacy.Owner.GetAsync($"{Url}?q={new string('a', 2100)}")).FieldError("q").Should().Be("COMMON.TOO_LONG");

    [Fact] // US-07-02-AC7, TS-07-015
    public async Task Inactive_patients_only_on_request_and_merged_or_anonymized_never()
    {
        var phone = NewPhone();
        var patients = new Dictionary<string, Guid>();
        Guid? remains = null;
        foreach (var status in new[] { "Active", "Inactive", "Merged", "Anonymized" })
        {
            patients[status] = (await CreateAsync("Status Test", phone)).Id;
            remains = await pharmacy.SetPatientStatusAsync(patients[status], status) ?? remains;
        }

        Ids(await pharmacy.Owner.GetAsync($"{Url}?phone={phone}")).Should().BeEquivalentTo([patients["Active"], remains!.Value], "a merged record is not shown, but finds the patient who remains");
        Ids(await pharmacy.Owner.GetAsync($"{Url}?phone={phone}&includeInactive=true")).Should().BeEquivalentTo([patients["Active"], patients["Inactive"], remains.Value]);
        (await pharmacy.Owner.GetAsync($"{Url}?phone={phone}&pageSize=500")).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-07-02 authorization rules
    public async Task At_most_60_searches_per_minute_and_user()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        var responses = new List<ApiResponse>();
        for (var i = 0; i < 7; i++)
        {
            responses.AddRange(await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => cashier.GetAsync($"{Url}?q=nobody"))));
        }

        responses.Count(r => r.Status == 200).Should().BeInRange(60, 69); // more than 60 only when the minute changes during the test
        responses.Where(r => r.Status != 200).Should().OnlyContain(r => r.Status == 429 && r.Code == "COMMON.RATE_LIMITED");
        (await pharmacy.Owner.GetAsync($"{Url}?q=nobody")).Status.Should().Be(200, "the limit is per user");
    }

    [Fact] // US-07-03-AC1, AC2, AC3, TS-07-018, TS-07-019, TS-07-020
    public async Task Consent_events()
    {
        var patient = await CreateAsync("Consent Patient", NewPhone());
        var url = $"{Url}/{patient.Id}/consents";
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);

        var granted = await pharmacist.PostAsync(url, new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" });
        granted.Status.Should().Be(201, granted.Text);
        granted["recordedBy"].GetGuid().Should().Be(pharmacist.Id);
        granted["branchId"].GetGuid().Should().Be(pharmacy.BranchId);
        granted["recordedAt"].GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        (await pharmacist.PostAsync(url, new { purpose = "MedicalDataStorage", status = "Granted", method = "Written" })).Code.Should().Be("PATIENTS.CONSENT_STATE_UNCHANGED");

        await pharmacist.PostAsync(url, new { purpose = "Notifications", status = "Granted", method = "Verbal" });
        var parallel = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => pharmacist.PostAsync(url, new { purpose = "Notifications", status = "Withdrawn", method = "Electronic", note = "By phone" })));
        parallel.Select(r => r.Status).Should().BeEquivalentTo([201, 409, 409, 409]);

        var history = await pharmacist.GetAsync(url);
        history["effective"].GetProperty("MedicalDataStorage").GetString().Should().Be("Granted");
        history["effective"].GetProperty("Notifications").GetString().Should().Be("Withdrawn");
        history["items"].EnumerateArray().Where(e => e.GetProperty("purpose").GetString() == "Notifications").Select(e => e.GetProperty("status").GetString()).Should().Equal("Granted", "Withdrawn");
        (await pharmacy.AuditCountAsync("PATIENTS.CONSENT_CHANGED", patient.Id)).Should().Be(3);

        foreach (var sql in new[] { "UPDATE patients.patient_consents SET status = 'Granted'", "DELETE FROM patients.patient_consents", "TRUNCATE patients.patient_consents" })
        {
            await pharmacy.Invoking(p => p.ExecuteAsync(sql)).Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
        }
    }

    [Fact] // US-07-03 error scenarios, SPEC-07 §11 rule 4
    public async Task Invalid_consent_and_branch_header()
    {
        var url = $"{Url}/{(await CreateAsync("Consent Errors", NewPhone())).Id}/consents";
        var invalid = await pharmacy.Owner.PostAsync(url, new { purpose = "Marketing", status = "Yes", method = "SystemMerge", note = new string('n', 501) });
        invalid["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("purpose", "status", "method", "note");
        (await pharmacy.Owner.GetAsync($"{Url}/{Guid.NewGuid()}/consents")).Code.Should().Be("PATIENTS.NOT_FOUND");

        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        (await PostWithBranchAsync(pharmacist, url, pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await PostWithBranchAsync(pharmacist, url, Guid.NewGuid())).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
        (await PostWithBranchAsync(pharmacy.Owner, url, pharmacy.OtherBranchId))["branchId"].GetGuid().Should().Be(pharmacy.OtherBranchId);
    }

    [Fact] // US-07-03-AC5, TS-07-022
    public async Task Other_modules_read_the_notification_consent()
    {
        var patient = await CreateAsync("Notified", NewPhone());
        var consents = pharmacy.Factory.Services.GetRequiredService<IPatientConsents>();

        (await consents.GetNotificationConsentAsync(pharmacy.OrganizationId, patient.Id, default)).Should().BeNull();
        foreach (var status in new[] { "Granted", "Withdrawn" })
        {
            await pharmacy.Owner.PostAsync($"{Url}/{patient.Id}/consents", new { purpose = "Notifications", status, method = "Verbal" });
            (await consents.GetNotificationConsentAsync(pharmacy.OrganizationId, patient.Id, default)).Should().Be(status);
        }
    }

    private static async Task<ApiResponse> PostWithBranchAsync(TestUser user, string url, Guid branchId)
    {
        using var client = user.Pharmacy.Client();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Token);
        client.DefaultRequestHeaders.Add("X-Branch-Id", branchId.ToString());
        using var response = await client.PostAsync(new Uri(url, UriKind.Relative), System.Net.Http.Json.JsonContent.Create(new { purpose = "Notifications", status = "Granted", method = "Verbal" }));
        return await TestUser.ReadAsync(response);
    }
}
