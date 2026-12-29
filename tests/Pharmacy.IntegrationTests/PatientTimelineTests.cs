using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Everything that happened with a patient in one list (US-07-12).</summary>
public sealed class PatientTimelineTests(TwoPharmacies pharmacies) : IClassFixture<TwoPharmacies>
{
    private readonly TestPharmacy pharmacy = pharmacies.Pharmacy;

    private static string Url(Guid patient, string path = "") => $"/api/v1/patients/{patient}{path}";

    private static async Task<ApiResponse> OkAsync(Task<ApiResponse> call)
    {
        var answer = await call;
        answer.Status.Should().BeInRange(200, 299, answer.Text);
        return answer;
    }

    private static List<JsonElement> Items(ApiResponse page)
    {
        page.Status.Should().Be(200, page.Text);
        return [.. page["items"].EnumerateArray()];
    }

    private static List<string?> Types(ApiResponse page) => [.. Items(page).Select(i => i.Text("type"))];

    private Task<string> LogAsync(Guid patient) => pharmacy.ScalarAsync<string>(
        "SELECT coalesce(string_agg(array_to_string(data_categories, ',') || ' ' || user_id, '|' ORDER BY seq), '') FROM patients.patient_access_logs WHERE patient_id = @p AND 'Timeline' = ANY (data_categories)", ("p", patient));

    private sealed record Story(Guid Patient, ApiResponse Sale, ApiResponse Elsewhere, ApiResponse Prescription);

    /// <summary>One event of every type but a merge; the newest is the sale of the other branch.</summary>
    private async Task<Story> LiveAsync()
    {
        var owner = pharmacy.Owner;
        var patient = await pharmacy.PatientAsync("Timeline Patient");
        var view = await owner.GetAsync(Url(patient));
        await OkAsync(owner.PutAsync(Url(patient), new { fullName = "Timeline Patient", mobilePhone = "01012345678", email = "t@example.eg" }, view.ETag));
        await OkAsync(owner.PostAsync(Url(patient, "/consents"), new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" }));
        var (ingredient, medicine) = (await pharmacy.IngredientAsync(), await pharmacy.InStockAsync(200));
        await pharmacy.BatchAsync(medicine, 100, branch: pharmacy.OtherBranchId);
        var medicineUrl = $"{CatalogData.Medicines}/{medicine}";
        await OkAsync(owner.PutAsync($"{medicineUrl}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, (await owner.GetAsync(medicineUrl)).ETag));
        var allergy = await OkAsync(owner.PostAsync(Url(patient, "/allergies"), new { activeIngredientId = ingredient, reaction = "Zzrash", severity = "Severe", source = "PatientReported" }));
        var condition = await OkAsync(owner.PostAsync(Url(patient, "/conditions"), new { name = "Zzasthma" }));
        await OkAsync(owner.PostAsync(Url(patient, $"/conditions/{condition.Id}/status"), new { status = "Resolved", reason = "Zzwell again" }));
        await OkAsync(owner.PostAsync(Url(patient, "/notes"), new { text = "Zznote" }));
        var rx = await pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));
        var drawer = await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Pharmacist));
        var sale = Completed(await drawer.User.PostAsync(pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, patientId = patient, lines = new[] { rx.Dispense(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10,
            allergyAcknowledgements = new[] { new { medicineId = medicine, allergyId = allergy.Id, reasonCode = "PrescriberConfirmed" } },
        }, key: CashDrawer.NewKey()));
        await OkAsync(owner.PostAsync(Url(patient, $"/allergies/{allergy.Id}/status"), new { status = "Inactive", reason = "Zztolerates it" }));
        var other = $"/api/v1/branches/{pharmacy.OtherBranchId}";
        var current = await owner.GetAsync($"{other}/cash-sessions/current");
        var session = current.Status == 200 && current.Body.ValueKind == JsonValueKind.Object ? current.Id : (await OkAsync(owner.PostAsync($"{other}/cash-sessions", new { openingFloat = 0 }, key: CashDrawer.NewKey()))).Id;
        var elsewhere = Completed(await owner.PostAsync($"{other}/sales", new { cashSessionId = session, patientId = patient, lines = new[] { Line(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10 }, key: CashDrawer.NewKey()));
        return new Story(patient, sale, elsewhere, rx);
    }

    [Fact] // US-07-12-AC1, TS-07-079
    public async Task All_events_are_in_order_with_their_links_and_one_log_entry()
    {
        var story = await LiveAsync();
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist, allBranches: true);

        var page = await pharmacist.GetAsync(Url(story.Patient, "/timeline?limit=20"));

        var items = Items(page);
        Types(page).Should().BeEquivalentTo("Sale", "AllergyStatusChanged", "Sale", "Dispensing", "AllergyAlertAcknowledged", "PrescriptionRegistered", "NoteAdded", "ConditionStatusChanged", "ConditionRecorded",
            "AllergyRecorded", "ConsentChanged", "ProfileUpdated", "ProfileCreated");
        items.Select(i => i.GetProperty("occurredAt").GetDateTimeOffset()).Should().BeInDescendingOrder();
        page.Body.IsNull("nextCursor").Should().BeTrue();
        (await LogAsync(story.Patient)).Should().Be($"Timeline {pharmacist.Id}");
        JsonElement The(string type) => items.First(i => i.Text("type") == type);
        items[0].GetProperty("linkId").GetGuid().Should().Be(story.Elsewhere.Id);
        (items[0].Text("linkTarget"), items[0].Text("reference"), items[0].Text("status"), items[0].Text("branchName")).Should().Be(("Sale", story.Elsewhere["invoiceNumber"].GetString(), "Completed", "فرع الإسكندرية"));
        (The("Dispensing").Text("linkTarget"), The("Dispensing").GetProperty("linkId").GetGuid(), The("Dispensing").Text("reference")).Should().Be(("Prescription", story.Prescription.Id, story.Prescription["number"].GetString()));
        The("AllergyAlertAcknowledged").GetProperty("linkId").GetGuid().Should().Be(story.Sale.Id);
        (The("AllergyRecorded").Text("linkTarget"), The("ConsentChanged").Text("reference"), The("ConsentChanged").Text("status")).Should().Be(("Allergies", "MedicalDataStorage", "Granted"));
        items.Should().OnlyContain(i => !string.IsNullOrEmpty(i.Text("userName")) && i.IsNull("mergedFrom"), "also the events that only the audit log knows have a name");
        page.Text.Should().NotContainEquivalentOf("zz", "the timeline says what happened, not which allergy or condition");
    }

    [Fact] // US-07-12-AC1 "a nextCursor when more exist", TS-07-079, edge case "identical timestamps"
    public async Task Pages_have_no_gap_and_no_repetition()
    {
        var story = await LiveAsync();
        await pharmacy.ExecuteAsync("""
            INSERT INTO patients.patient_notes (id, organization_id, patient_id, text, author_id, author_name, created_at)
            SELECT gen_random_uuid(), @o, @p, 'At once', @u, 'Test', now() FROM generate_series(1, 8);
            """, ("o", pharmacy.OrganizationId), ("p", story.Patient), ("u", pharmacy.OwnerId));
        var whole = Items(await pharmacy.Owner.GetAsync(Url(story.Patient, "/timeline?limit=100"))).Select(i => i.GetProperty("id").GetGuid()).ToList();
        whole.Should().HaveCount(21).And.OnlyHaveUniqueItems();

        var (pieces, cursor) = (new List<Guid>(), (string?)null);
        do
        {
            var page = await pharmacy.Owner.GetAsync(Url(story.Patient, $"/timeline?limit=3{(cursor is null ? "" : $"&cursor={cursor}")}"));
            pieces.AddRange(Items(page).Select(i => i.GetProperty("id").GetGuid()));
            cursor = page["nextCursor"].GetString();

            // Something new appears only at the beginning.
            if (pieces.Count == 6) await OkAsync(pharmacy.Owner.PostAsync(Url(story.Patient, "/notes"), new { text = "Meanwhile" }));
        }
        while (cursor is not null);

        pieces.Should().Equal(whole);
    }

    [Fact] // US-07-12-AC2, TS-07-080, FR-07-030
    public async Task Without_the_medical_permission_nothing_medical_is_shown_or_logged()
    {
        var story = await LiveAsync();
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        var page = await cashier.GetAsync(Url(story.Patient, "/timeline"));

        Types(page).Should().Equal("Sale", "ConsentChanged", "ProfileUpdated", "ProfileCreated");
        Items(page)[0].GetProperty("linkId").GetGuid().Should().Be(story.Sale.Id, "sales of other branches are not shown");
        Items(await cashier.GetAsync(Url(story.Patient, "/timeline?types=AllergyRecorded,PatientMerged,PrescriptionRegistered"))).Should().BeEmpty("asking for them does not help");
        (await LogAsync(story.Patient)).Should().BeEmpty();
    }

    [Fact] // US-07-12-AC3, AC4, TS-07-081, TS-07-082 and the validation rules
    public async Task Types_filter_and_are_checked()
    {
        var story = await LiveAsync();
        Types(await pharmacy.Owner.GetAsync(Url(story.Patient, "/timeline?types=AllergyRecorded,AllergyAlertAcknowledged"))).Should().Equal("AllergyAlertAcknowledged", "AllergyRecorded");
        Types(await pharmacy.Owner.GetAsync(Url(story.Patient, "/timeline?types=ProfileCreated"))).Should().Equal("ProfileCreated");
        (await LogAsync(story.Patient)).Split('|').Should().HaveCount(1, "the second answer cannot have medical data");
        foreach (var (query, field) in new[] { ("types=Diagnosis", "types"), ("types=Sale,Diagnosis", "types"), ("limit=0", "limit"), ("limit=101", "limit"), ("cursor=x", "cursor") })
        {
            var refused = await pharmacy.Owner.GetAsync(Url(story.Patient, $"/timeline?{query}"));
            (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"), query);
            refused.FieldError(field).Should().NotBeNull(query);
        }
    }

    [Fact] // US-07-12-AC1 (amended 2026-12-29): the answer "no known allergies" is an event, the status that follows from an allergy is not
    public async Task The_answer_about_allergies_in_general_is_an_event()
    {
        var patient = await pharmacy.PatientAsync();
        await OkAsync(pharmacy.Owner.PostAsync(Url(patient, "/consents"), new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" }));
        await OkAsync(pharmacy.Owner.PutAsync(Url(patient, "/allergy-status"), new { allergyStatus = "NoKnownAllergies" }));
        await OkAsync(pharmacy.Owner.PostAsync(Url(patient, "/allergies"), new { substanceText = "Latex", severity = "Mild", source = "Document" }));

        var page = await pharmacy.Owner.GetAsync(Url(patient, "/timeline?types=AllergyRecorded,AllergyStatusChanged"));

        Types(page).Should().Equal("AllergyRecorded", "AllergyStatusChanged");
        (Items(page)[1].Text("status"), Items(page)[1].Text("linkTarget"), Items(page)[1].Text("userName")).Should().Be(("General", "Allergies", await pharmacy.ScalarAsync<string>("SELECT full_name FROM identity.users WHERE id = @u", ("u", pharmacy.OwnerId))));
        Types(await (await pharmacy.UserAsync(SystemRoles.Cashier)).GetAsync(Url(patient, "/timeline"))).Should().Equal("ConsentChanged", "ProfileCreated");
    }

    [Fact] // US-07-12-AC5, AC6, TS-07-083 (CS-08)
    public async Task It_needs_the_permission_and_the_own_pharmacy()
    {
        var patient = await pharmacy.PatientAsync();
        var denied = await (await pharmacy.UserAsync(SystemRoles.Accountant)).GetAsync(Url(patient, "/timeline"));
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        foreach (var (who, id) in new[] { (pharmacies.Outsider, patient), (pharmacy.Owner, Guid.NewGuid()) })
        {
            var unknown = await who.GetAsync(Url(id, "/timeline"));
            (unknown.Status, unknown.Code).Should().Be((404, "PATIENTS.NOT_FOUND"));
        }
    }

    [Fact] // US-07-12 error scenario, BR-07-004: it fails closed
    public async Task Without_the_log_nothing_medical_is_shown()
    {
        var story = await LiveAsync();
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            var refused = await pharmacy.Owner.GetAsync(Url(story.Patient, "/timeline"));
            (refused.Status, refused.Code, refused.Text.Contains("Allergy", StringComparison.Ordinal)).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE", false));
            (await cashier.GetAsync(Url(story.Patient, "/timeline"))).Status.Should().Be(200, "this answer needs no entry");
        }
        finally
        {
            await pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }
    }

    [Fact] // US-07-12 edge case "merged from", US-07-15-AC2, TS-07-097
    public async Task Events_of_a_merged_record_say_where_they_come_from()
    {
        var story = await LiveAsync();
        var target = await pharmacy.PatientAsync("Timeline Target");
        var code = (await pharmacy.Owner.GetAsync(Url(story.Patient)))["patientCode"].GetString();
        await OkAsync(pharmacy.Owner.PostAsync(Url(target, "/merge"), new { sourcePatientId = story.Patient, reason = "Registered twice" }, key: CashDrawer.NewKey()));

        foreach (var id in new[] { target, story.Patient })
        {
            var items = Items(await pharmacy.Owner.GetAsync(Url(id, "/timeline?limit=100")));
            var merge = items.Single(i => i.Text("type") == "PatientMerged");
            (merge.Text("reference"), merge.IsNull("mergedFrom"), merge.GetProperty("linkId").GetGuid()).Should().Be((code, true, target));
            items.Count(i => i.Text("mergedFrom") == code).Should().Be(13, "everything of the source");
            items.Where(i => i.IsNull("mergedFrom")).Select(i => i.Text("type")).Should().BeEquivalentTo("PatientMerged", "ProfileCreated", "ConsentChanged");
        }

        (await LogAsync(story.Patient)).Should().BeEmpty("both answers are about the patient who remains");
        (await LogAsync(target)).Split('|').Should().HaveCount(2);
    }
}
