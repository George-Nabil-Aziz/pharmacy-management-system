using System.Text.Json;
using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Removing the identity of a patient for good (US-07-17).</summary>
public sealed class PatientAnonymizationTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Name = "Common Patient", Phone = "01012345678";

    // Everything typed about the person of the first test contains one of these, and nothing else in the database does.
    private const string FullName = "Zaghloula Qassimeyya زغلولة القاسمية", OwnPhone = "01155667788", NationalId = "28812240199887", Marker = "zzperson";
    // The last four digits of the national ID alone also occur in random ids, so they are searched as a whole value (column, JSON) and masked.
    private const string LastFour = ",9887,";
    private static readonly string[] Traces = ["Zaghloula", "Qassimeyya", "زغلول", "قاسمي", "1155667788", "8877665511", NationalId, LastFour, "\"9887\"", "•9887", Marker, "1988-12-24"];

    private static string Url(Guid patient, string path = "") => $"/api/v1/patients/{patient}{path}";

    private async Task<ApiResponse> CreateAsync(string name = Name) => await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = name, mobilePhone = Phone, confirmNotDuplicate = true });

    private Task<ApiResponse> AnonymizeAsync(ApiResponse patient, string? code = null, string? reason = "Patient erasure request", string? key = null, TestUser? by = null)
        => (by ?? pharmacy.Owner).PostAsync(Url(patient.Id, "/anonymize"), new { confirmationCode = code ?? patient["patientCode"].GetString(), reason }, key: key ?? CashDrawer.NewKey());

    private static async Task<ApiResponse> OkAsync(Task<ApiResponse> call)
    {
        var answer = await call;
        answer.Status.Should().BeInRange(200, 299, answer.Text);
        return answer;
    }

    private async Task<Dictionary<string, long>> CountsAsync(Guid patient)
    {
        var counts = new Dictionary<string, long>();
        foreach (var table in new[] { "sales.sales", "prescriptions.prescriptions", "patients.patient_consents", "patients.patient_access_logs", "patients.patient_allergies", "patients.patient_conditions", "patients.patient_notes", "patients.allergy_alert_acknowledgements" })
        {
            counts[table] = await pharmacy.ScalarAsync<long>($"SELECT count(*) FROM {table} WHERE patient_id = @p", ("p", patient));
        }

        return counts;
    }

    private async Task<int> FilesWithAsync(string text)
    {
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(pharmacy.Factory.FilesPath, "*", SearchOption.AllDirectories))
        {
            if ((await File.ReadAllTextAsync(file)).Contains(text, StringComparison.Ordinal)) count++;
        }

        return count;
    }

    [Fact] // US-07-17-AC1, AC2, AC6, TS-07-109, TS-07-110, TS-07-114, FR-07-039, NFR-07-006, SPEC-07 edge case 15
    public async Task Nothing_of_the_person_stays_anywhere_in_the_database()
    {
        var owner = pharmacy.Owner;
        await pharmacy.SetAsync("/api/v1/settings/organization", "CollectNationalId", true);
        var patient = await OkAsync(owner.PostAsync("/api/v1/patients", new
        {
            fullName = FullName, mobilePhone = OwnPhone, email = $"{Marker}@example.eg", addressLine = $"12 {Marker} street", dateOfBirth = "1988-12-24", gender = "Female", nationalId = NationalId,
        }));
        var (id, url) = (patient.Id, Url(patient.Id));
        await OkAsync(owner.PostAsync($"{url}/deactivate", new { reason = $"{Marker} moved" }));
        await OkAsync(owner.PostAsync($"{url}/reactivate"));
        await OkAsync(owner.PostAsync($"{url}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal", note = $"{Marker} said yes" }));
        await OkAsync(owner.PostAsync($"{url}/consents", new { purpose = "Notifications", status = "Granted", method = "Verbal" }));

        var (ingredient, medicine) = (await pharmacy.IngredientAsync(), await pharmacy.InStockAsync(500));
        var medicineUrl = $"{CatalogData.Medicines}/{medicine}";
        await OkAsync(owner.PutAsync($"{medicineUrl}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, (await owner.GetAsync(medicineUrl)).ETag));
        var allergy = await OkAsync(owner.PostAsync($"{url}/allergies", new { activeIngredientId = ingredient, reaction = $"{Marker} rash", severity = "Severe", source = "PatientReported" }));
        var other = await OkAsync(owner.PostAsync($"{url}/allergies", new { substanceText = $"{Marker} dye", severity = "Mild", source = "Document" }));
        await OkAsync(owner.PostAsync($"{url}/allergies/{other.Id}/status", new { status = "Inactive", reason = $"{Marker} tolerates it" }));
        var condition = await OkAsync(owner.PostAsync($"{url}/conditions", new { name = $"{Marker} disease", code = "ZZ9", codeSystem = "Own", onsetYear = 2001 }));
        await OkAsync(owner.PostAsync($"{url}/conditions/{condition.Id}/status", new { status = "Resolved", reason = $"{Marker} is well" }));
        var note = await OkAsync(owner.PostAsync($"{url}/notes", new { text = $"{Marker} prefers syrups" }));
        await OkAsync(owner.PostAsync($"{url}/notes", new { text = $"{Marker} or tablets", amendsNoteId = note.Id }));

        // Sales in every status, and a prescription that is finished.
        var drawer = await CashDrawer.OpenAsync(owner, 100);
        var saleKey = CashDrawer.NewKey();
        object Sale(object[] lines, decimal total) => new
        {
            cashSessionId = drawer.Id, patientId = id, lines, payments = new[] { Cash(total) }, expectedTotal = total,
            allergyAcknowledgements = new[] { new { medicineId = medicine, allergyId = allergy.Id, reasonCode = "Other", reasonText = $"{Marker} took it before" } },
        };
        var body = Sale([Line(medicine, 2)], 20);
        var sold = Completed(await owner.PostAsync(pharmacy.Url(), body, key: saleKey));
        var returned = Completed(await owner.PostAsync(pharmacy.Url(), Sale([Line(medicine)], 10), key: CashDrawer.NewKey()));
        Completed(await drawer.ReturnAsync(returned.Id, [returned.Back(10)]));
        var voided = Completed(await owner.PostAsync(pharmacy.Url(), Sale([Line(medicine)], 10), key: CashDrawer.NewKey()));
        await OkAsync(owner.VoidAsync(voided.Id));
        var rxKey = Guid.NewGuid();
        var prescription = await OkAsync(owner.RegisterAsync(new { patientId = id, notes = "From the clinic" }, key: rxKey));
        await pharmacy.SetStatusAsync(prescription.Id, "FullyDispensed");
        await OkAsync(owner.GetAsync($"{url}/medication-history"));
        var export = await OkAsync(owner.PostAsync($"{url}/exports", key: CashDrawer.NewKey()));
        await pharmacy.RunExportsAsync();
        (await FilesWithAsync(Marker)).Should().Be(1);
        (await PatientPrivacyTests.LeftoversAsync(pharmacy, Traces)).Should().Contain([$"patients.patients: {LastFour}", "sales.sales: Zaghloula", $"patients.patient_notes: {Marker}"], "the search finds what is there");
        var before = await CountsAsync(id);
        before.Values.Should().OnlyContain(count => count > 0);

        var key = CashDrawer.NewKey();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var answer = await AnonymizeAsync(patient, code: patient["patientCode"].GetString()!.ToLowerInvariant(), key: key);
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));

        answer.Status.Should().Be(200, answer.Text);
        (answer.Id, answer["status"].GetString(), answer["patientCode"].GetString()).Should().Be((id, "Anonymized", patient["patientCode"].GetString()));
        (await PatientPrivacyTests.LeftoversAsync(pharmacy, Traces)).Should().BeEmpty();
        (await FilesWithAsync(Marker)).Should().Be(0, "earlier copies of the data are deleted");
        (await owner.GetAsync($"/api/v1/exports/{export.Id}/file")).Code.Should().Be("EXPORTS.EXPIRED");
        (await pharmacy.ScalarAsync<bool>("""
            SELECT full_name = 'Anonymized patient' AND status = 'Anonymized' AND anonymized_at IS NOT NULL
                AND num_nonnulls(name_normalized, mobile_phone_e164, email, address_line, date_of_birth, birth_year, gender, national_id_encrypted, national_id_last4, deactivation_reason) = 0
            FROM patients.patients WHERE id = @p
            """, ("p", id))).Should().BeTrue();

        // AC2: rows, links and coded values stay.
        var after = await CountsAsync(id);
        after.Should().BeEquivalentTo(before);
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(concat_ws('|', active_ingredient_id, severity, status), ' ' ORDER BY recorded_at) FROM patients.patient_allergies WHERE patient_id = @p", ("p", id)))
            .Should().Be($"{ingredient}|Severe|Active Mild|Inactive");
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(DISTINCT reason_code, ',') FROM patients.allergy_alert_acknowledgements WHERE patient_id = @p", ("p", id))).Should().Be("Other");
        foreach (var sale in new[] { sold, returned, voided })
        {
            var now = await owner.GetAsync(pharmacy.Url($"/{sale.Id}"));
            now["patient"].GetProperty("id").GetGuid().Should().Be(id);
            now["patient"].Text("fullName").Should().Be("Anonymized patient");
        }

        var rx = await pharmacy.PrescriptionNowAsync(prescription.Id);
        (rx["patientName"].GetString(), rx["notes"].GetString()).Should().Be(("Anonymized patient", "From the clinic"), "prescriptions stay as they are (REG-01)");
        (await owner.GetAsync($"{url}/access-logs"))["items"].GetArrayLength().Should().BeGreaterThan(5);
        await pharmacy.AssertSalesAsync();

        // The audit has the reason and nothing of the person; the same key does nothing again.
        var audit = await pharmacy.ScalarAsync<string>("SELECT before_json::text || after_json::text FROM platform.audit_logs WHERE action = 'PATIENTS.ANONYMIZED' AND entity_id = @p", ("p", id));
        audit.Should().Contain("Patient erasure request").And.Contain("Anonymized");
        (await AnonymizeAsync(patient, code: patient["patientCode"].GetString()!.ToLowerInvariant(), key: key)).Text.Should().Be(answer.Text);
        (await pharmacy.AuditCountAsync("PATIENTS.ANONYMIZED", id)).Should().Be(1);

        // Answers that the server had stored for a repeated request.
        var replayed = await owner.PostAsync(pharmacy.Url(), body, key: saleKey);
        (replayed.Id, replayed["patient"].GetProperty("fullName").GetString()).Should().Be((sold.Id, "Anonymized patient"));
        (await owner.RegisterAsync(new { patientId = id, notes = "From the clinic" }, key: rxKey))["patientName"].GetString().Should().Be("Anonymized patient");
        await pharmacy.SetAsync("/api/v1/settings/organization", "CollectNationalId", false);
    }

    [Theory] // US-07-17-AC3, TS-07-111, FR-07-040
    [InlineData("PendingVerification", true)]
    [InlineData("Verified", true)]
    [InlineData("PartiallyDispensed", true)]
    [InlineData("Draft", false)]
    [InlineData("Cancelled", false)]
    [InlineData("Expired", false)]
    public async Task An_active_prescription_is_in_the_way(string status, bool blocks)
    {
        var patient = await CreateAsync();
        var prescription = await pharmacy.PrescriptionAsync(new { patientId = patient.Id });
        await pharmacy.SetStatusAsync(prescription.Id, status);

        var answer = await AnonymizeAsync(patient);

        if (!blocks)
        {
            answer.Status.Should().Be(200, answer.Text);
            return;
        }

        (answer.Status, answer.Code).Should().Be((409, "PATIENTS.ANONYMIZATION_NOT_PERMITTED"));
        answer["blockingReasons"].EnumerateArray().Select(r => r.GetString()).Should().Equal("ActivePrescription");
        (await pharmacy.Owner.GetAsync(Url(patient.Id)))["fullName"].GetString().Should().Be(Name);
        (await pharmacy.AuditCountAsync("PATIENTS.ANONYMIZED", patient.Id)).Should().Be(0);
    }

    [Fact] // US-07-17-AC3, TS-07-111: the register of controlled medicines
    public async Task An_entry_of_the_controlled_register_is_in_the_way()
    {
        var patient = await CreateAsync();
        var medicine = await pharmacy.InStockAsync(100, prescriptionClass: "Controlled");
        var rx = await pharmacy.VerifiedAsync(patient.Id, PrescriptionData.Item(medicine));
        var drawer = await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Pharmacist));
        await drawer.SoldAsync(20, rx.Dispense(medicine, 2));

        var answer = await AnonymizeAsync(patient);

        answer["blockingReasons"].EnumerateArray().Select(r => r.GetString()).Should().Equal("ControlledRegisterEntry");
    }

    [Fact] // US-07-17-AC4 and error scenarios, TS-07-112, VR-07-025
    public async Task The_code_and_a_reason_without_the_name_are_needed()
    {
        var patient = await CreateAsync();
        var refused = await AnonymizeAsync(patient, code: "PAT-999999", reason: "x");
        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        refused.FieldError("confirmationCode").Should().Be("PATIENTS.ANONYMIZE_CONFIRMATION_MISMATCH");
        refused.FieldError("reason").Should().Be("PATIENTS.REASON_REQUIRED");
        var known = await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = "Samira Adel Mansour", mobilePhone = Phone, email = "samira@example.eg", confirmNotDuplicate = true });
        foreach (var (who, reason) in new[]
        {
            (patient, $"Asked by {Name.ToUpperInvariant()} herself"), (patient, $"She called from {Phone}"), (known, "Mansour, Samira asked for it"), (known, "Mail from SAMIRA@example.eg"),
            (known, "Her ID is ٢٩٠٠١٠١ 1234567"),
        })
        {
            (await AnonymizeAsync(who, reason: reason)).FieldError("reason").Should().Be("PATIENTS.REASON_NAMES_PATIENT", reason);
        }

        (await pharmacy.Owner.PostAsync(Url(patient.Id, "/anonymize"), new { confirmationCode = patient["patientCode"].GetString(), reason = "Patient erasure request" })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await pharmacy.Owner.GetAsync(Url(patient.Id)))["status"].GetString().Should().Be("Active");
    }

    [Fact] // US-07-17-AC5, TS-07-113, BR-07-013
    public async Task An_anonymized_patient_stays_so_and_cannot_be_used()
    {
        var patient = await CreateAsync();
        await OkAsync(pharmacy.Owner.PostAsync(Url(patient.Id, "/consents"), new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" }));
        await OkAsync(AnonymizeAsync(patient));
        var (medicine, drawer) = (await pharmacy.InStockAsync(100), await pharmacy.DrawerAsync());

        foreach (var response in new[]
        {
            await pharmacy.Owner.PutAsync(Url(patient.Id), new { fullName = Name, mobilePhone = Phone }, (await pharmacy.Owner.GetAsync(Url(patient.Id))).ETag),
            await pharmacy.Owner.PostAsync(Url(patient.Id, "/reactivate")),
            await pharmacy.Owner.PostAsync(Url(patient.Id, "/allergies"), new { substanceText = "Latex", severity = "Mild", source = "Document" }),
            await pharmacy.Owner.PostAsync(Url(patient.Id, "/conditions"), new { name = "Asthma" }),
            await pharmacy.Owner.PostAsync(Url(patient.Id, "/notes"), new { text = "Prefers syrups" }),
            await pharmacy.Owner.PostAsync(Url(patient.Id, "/consents"), new { purpose = "Notifications", status = "Granted", method = "Verbal" }),
            await drawer.User.PostAsync(pharmacy.Url(), new { cashSessionId = drawer.Id, patientId = patient.Id, lines = new[] { Line(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10 }, key: CashDrawer.NewKey()),
            await AnonymizeAsync(patient),
        })
        {
            (response.Status, response.Code).Should().Be((422, "PATIENTS.PATIENT_ANONYMIZED"));
        }

        (await pharmacy.Owner.RegisterAsync(new { patientId = patient.Id })).Code.Should().Be("PRESCRIPTIONS.PATIENT_INVALID");
        (await pharmacy.Owner.GetAsync($"/api/v1/patients?code={patient["patientCode"].GetString()}&includeInactive=true"))["totalCount"].GetInt32().Should().Be(0);
        var view = await pharmacy.Owner.GetAsync(Url(patient.Id));
        (view["fullName"].GetString(), view.Body.IsNull("mobilePhone"), view.Body.IsNull("anonymizedAt")).Should().Be(("Anonymized patient", true, false));
    }

    [Fact] // US-07-17-AC5: TS-07-113, search by the former phone
    public async Task An_anonymized_patient_is_not_found_by_the_old_name_or_phone()
    {
        const string phone = "01233344455";
        var patient = await pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = "Gharam Unfindable", mobilePhone = phone });
        (await pharmacy.Owner.PostAsync(Url(patient.Id, "/deactivate"), new { reason = "Moved abroad" })).Status.Should().Be(200);
        await OkAsync(AnonymizeAsync(patient)); // an inactive patient can be anonymized too
        foreach (var query in new[] { $"phone={phone}", "phone=344455", "q=unfindable", "q=anonymized" })
        {
            (await pharmacy.Owner.GetAsync($"/api/v1/patients?{query}&includeInactive=true"))["totalCount"].GetInt32().Should().Be(0, query);
        }
    }

    [Fact] // US-07-17-AC7, TS-07-115
    public async Task Only_the_owner_anonymizes()
    {
        var patient = await CreateAsync();
        foreach (var role in new[] { SystemRoles.Manager, SystemRoles.Pharmacist, SystemRoles.Cashier })
        {
            var denied = await AnonymizeAsync(patient, by: await pharmacy.UserAsync(role));
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), role);
        }
    }

    [Fact] // US-07-17-AC3, AC6 at the same moment
    public async Task Simultaneous_requests_and_new_prescriptions_never_leave_a_mixed_state()
    {
        for (var i = 0; i < 5; i++)
        {
            var patient = await CreateAsync();
            var anonymize = Enumerable.Range(0, 3).Select(_ => AnonymizeAsync(patient)).ToList();
            var registered = Enumerable.Range(0, 3).Select(_ => pharmacy.Owner.RegisterAsync(new { patientId = patient.Id })).ToList();
            var sold = await Task.WhenAll(anonymize);
            var prescriptions = await Task.WhenAll(registered);

            sold.Count(r => r.Status == 200).Should().Be(1);
            sold.Where(r => r.Status != 200).Should().OnlyContain(r => r.Code == "PATIENTS.PATIENT_ANONYMIZED");
            prescriptions.Should().OnlyContain(r => r.Status == 201 || r.Code == "PRESCRIPTIONS.PATIENT_INVALID");
            (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescriptions WHERE patient_id = @p AND created_at > (SELECT anonymized_at FROM patients.patients WHERE id = @p)", ("p", patient.Id)))
                .Should().Be(0, "nothing is linked afterwards");
        }
    }

    [Fact] // CS-10: a failure in the middle leaves the patient as it was
    public async Task A_failure_leaves_everything_as_it_was()
    {
        var patient = await CreateAsync();
        var medicine = await pharmacy.InStockAsync(100);
        var drawer = await pharmacy.DrawerAsync();
        Completed(await drawer.User.PostAsync(pharmacy.Url(), new { cashSessionId = drawer.Id, patientId = patient.Id, lines = new[] { Line(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10 }, key: CashDrawer.NewKey()));
        foreach (var table in new[] { "patients.patients", "sales.sales", "platform.audit_logs" })
        {
            await pharmacy.DuringAsync(table, Faults.Error, async () => (await AnonymizeAsync(patient)).Status.Should().Be(500));
            (await pharmacy.Owner.GetAsync(Url(patient.Id)))["fullName"].GetString().Should().Be(Name);
            (await pharmacy.ScalarAsync<string>("SELECT patient_name FROM sales.sales WHERE patient_id = @p", ("p", patient.Id))).Should().Be(Name);
        }

        (await AnonymizeAsync(patient)).Status.Should().Be(200);
    }

    [Fact] // BR-06-016: the only new change of a sale is this one
    public async Task A_sale_still_allows_no_other_change()
    {
        var patient = await CreateAsync();
        var medicine = await pharmacy.InStockAsync(100);
        var drawer = await pharmacy.DrawerAsync();
        Completed(await drawer.User.PostAsync(pharmacy.Url(), new { cashSessionId = drawer.Id, patientId = patient.Id, lines = new[] { Line(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10 }, key: CashDrawer.NewKey()));
        foreach (var change in new[] { "patient_name = 'Somebody else'", "patient_name = 'Anonymized patient', total_amount = 1", "patient_name = 'Anonymized patient', cashier_name = 'x'" })
        {
            await pharmacy.Invoking(p => p.ExecuteAsync($"UPDATE sales.sales SET {change} WHERE patient_id = @p", ("p", patient.Id))).Should().ThrowAsync<PostgresException>(change);
        }
    }
}
