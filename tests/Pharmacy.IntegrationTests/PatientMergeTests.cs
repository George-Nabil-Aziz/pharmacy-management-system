using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Patients.Contracts;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Joining two records of one person (US-07-15).</summary>
public sealed class PatientMergeTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private const string Reason = "Registered twice by mistake";

    private static string Of(Guid patient, string path = "") => $"/api/v1/patients/{patient}{path}";

    private static async Task<ApiResponse> OkAsync(Task<ApiResponse> call)
    {
        var answer = await call;
        answer.Status.Should().BeInRange(200, 299, answer.Text);
        return answer;
    }

    private static string NewPhone() => $"010{Random.Shared.Next(10_000_000, 99_999_999)}";

    private async Task<Guid> PersonAsync(string name, string? medical = "Granted", string? notifications = null, string? phone = null)
    {
        var id = (await OkAsync(Pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = name, mobilePhone = phone ?? NewPhone(), confirmNotDuplicate = true }))).Id;
        foreach (var (purpose, status) in new[] { ("MedicalDataStorage", medical), ("Notifications", notifications) })
        {
            if (status is not null) await OkAsync(Pharmacy.Owner.PostAsync(Of(id, "/consents"), new { purpose, status, method = "Verbal" }));
        }

        return id;
    }

    private Task<ApiResponse> MergeAsync(Guid target, Guid? source, string? reason = Reason, string? key = null, TestUser? by = null)
        => (by ?? Pharmacy.Owner).PostAsync(Of(target, "/merge"), new { sourcePatientId = source, reason }, key: key ?? CashDrawer.NewKey());

    private async Task<Guid> AllergyAsync(Guid patient, Guid? ingredient, string severity = "Severe", string? reaction = null, string? text = null)
        => (await OkAsync(Pharmacy.Owner.PostAsync(Of(patient, "/allergies"), new { activeIngredientId = ingredient, substanceText = text, severity, reaction, source = "PatientReported" }))).Id;

    private async Task<Guid> MedicineWithAsync(Guid ingredient, string prescriptionClass = "OTC")
    {
        var medicine = await Pharmacy.InStockAsync(1000, prescriptionClass: prescriptionClass);
        var url = $"{CatalogData.Medicines}/{medicine}";
        await OkAsync(Pharmacy.Owner.PutAsync($"{url}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, (await Pharmacy.Owner.GetAsync(url)).ETag));
        return medicine;
    }

    private Task<ApiResponse> SellAsync(CashDrawer drawer, Guid? patient, object line, params object[] acknowledgements)
        => drawer.User.PostAsync(Pharmacy.Url(), new { cashSessionId = drawer.Id, patientId = patient, lines = new[] { line }, payments = new[] { Cash(10) }, expectedTotal = 10, allergyAcknowledgements = acknowledgements }, key: CashDrawer.NewKey());

    private static object Accepted(Guid medicineId, Guid allergyId) => new { medicineId, allergyId, reasonCode = "PrescriberConfirmed", reasonText = "Asked the doctor" };

    private Task<string> RowsAsync(string table, Guid patient) => Pharmacy.ScalarAsync<string>($"SELECT coalesce(string_agg(t::text, '|' ORDER BY t.id), '') FROM {table} t WHERE patient_id = @p", ("p", patient));

    private static List<Guid> Ids(ApiResponse page, string field = "id")
    {
        page.Status.Should().Be(200, page.Text);
        return [.. page["items"].EnumerateArray().Select(i => i.GetProperty(field).GetGuid())];
    }

    [Fact] // US-07-15-AC1, AC2, TS-07-096, TS-07-097, US-07-06-AC4
    public async Task Everything_of_the_source_is_seen_with_the_target_and_no_document_changes()
    {
        var (owner, drawer) = (Pharmacy.Owner, await Pharmacy.DrawerAsync(SystemRoles.Pharmacist));
        var (source, target) = (await PersonAsync("Mona Source"), await PersonAsync("Mona Target"));
        var (ingredient, other) = (await Pharmacy.IngredientAsync(), await Pharmacy.IngredientAsync());
        var (medicine, second) = (await MedicineWithAsync(ingredient), await MedicineWithAsync(other));
        var (allergy, own) = (await AllergyAsync(source, ingredient), await AllergyAsync(target, other));
        await AllergyAsync(source, null, text: "Latex");
        await OkAsync(owner.PostAsync(Of(source, "/conditions"), new { name = "Asthma" }));
        var note = await OkAsync(owner.PostAsync(Of(source, "/notes"), new { text = "Prefers syrups" }));
        await OkAsync(owner.PostAsync(Of(source, "/notes"), new { text = "Or tablets", amendsNoteId = note.Id }));
        await OkAsync(owner.PostAsync(Of(source, "/notes"), new { text = "Comes on Sundays" }));
        await OkAsync(owner.PostAsync(Of(source, "/consents"), new { purpose = "Notifications", status = "Granted", method = "Written" }));
        var first = Completed(await SellAsync(drawer, source, Line(medicine), Accepted(medicine, allergy)));
        var later = Completed(await SellAsync(drawer, source, Line(second)));
        var ofTarget = Completed(await SellAsync(drawer, target, Line(medicine)));
        var (draft, rx) = (await Pharmacy.PrescriptionAsync(new { patientId = source }), await Pharmacy.VerifiedAsync(source, PrescriptionData.Item(medicine)));
        var before = (await RowsAsync("sales.sales", source), await RowsAsync("prescriptions.prescriptions", source), await RowsAsync("patients.patient_access_logs", source));

        var merged = await MergeAsync(target, source);

        merged.Status.Should().Be(200, merged.Text);
        merged.Body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "patientCode", "sourcePatientId", "sourcePatientCode", "mergedAt");
        (merged.Id, merged["sourcePatientId"].GetGuid()).Should().Be((target, source));
        (await RowsAsync("sales.sales", source), await RowsAsync("prescriptions.prescriptions", source), await RowsAsync("patients.patient_access_logs", source)).Should().Be(before);
        (await Pharmacy.AuditCountAsync("PATIENTS.MERGED", target)).Should().Be(1);
        var audit = JsonElement.Parse(await Pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'PATIENTS.MERGED' AND entity_id = @t", ("t", target)));
        audit.GetProperty("moved").EnumerateObject().ToDictionary(m => m.Name, m => m.Value.GetInt32()).Should().BeEquivalentTo(
            new Dictionary<string, int> { ["allergies"] = 2, ["conditions"] = 1, ["notes"] = 3, ["consents"] = 2, ["acknowledgements"] = 1 });
        audit.GetProperty("differingFields").EnumerateArray().Select(f => f.GetString()).Should().Equal("fullName", "mobilePhone");
        audit.GetRawText().Should().NotContain("Mona").And.NotContain("Latex").And.NotContain(Reason, "the reason is kept where an anonymization can clear it");

        // The record that is left says where to go; the target shows what it had.
        var old = await owner.GetAsync(Of(source));
        (old["status"].GetString(), old["mergedInto"].GetProperty("id").GetGuid(), old["mergedInto"].Text("patientCode")).Should().Be(("Merged", target, merged["patientCode"].GetString()));
        var now = await owner.GetAsync(Of(target));
        now["fullName"].GetString().Should().Be("Mona Target", "the details of the target stay");
        var record = now["mergedRecords"].EnumerateArray().Should().ContainSingle().Subject;
        (record.GetProperty("id").GetGuid(), record.Text("fullName"), record.Text("mobilePhone"), record.Text("mergeReason")).Should().Be((source, "Mona Source", old["mobilePhone"].GetString(), Reason));

        // Medical data and histories, whichever of the two ids is asked for.
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        foreach (var id in new[] { target, source })
        {
            var allergies = await pharmacist.GetAsync(Of(id, "/allergies"));
            (allergies["allergyStatus"].GetString(), allergies["items"].GetArrayLength()).Should().Be(("HasAllergies", 3));
            (await pharmacist.GetAsync(Of(id, "/conditions")))["items"].GetArrayLength().Should().Be(1);
            (await pharmacist.GetAsync(Of(id, "/notes")))["items"].EnumerateArray().Select(n => n.Text("text")).Should().Equal("Comes on Sundays", "Prefers syrups", "Or tablets");
            Ids(await pharmacist.GetAsync(Of(id, "/medication-history")), "saleId").Should().Equal(ofTarget.Id, later.Id, first.Id);
            Ids(await pharmacist.GetAsync(Of(id, "/purchase-history"))).Should().Equal(ofTarget.Id, later.Id, first.Id);
            Ids(await pharmacist.GetAsync(Of(id, "/prescriptions"))).Should().BeEquivalentTo([draft.Id, rx.Id]);
            Ids(await pharmacist.GetAsync($"{Pharmacy.Prescriptions()}?patientId={id}")).Should().BeEquivalentTo([draft.Id, rx.Id]);
            Ids(await pharmacist.GetAsync(Pharmacy.Url($"?patientId={id}"))).Should().BeEquivalentTo([first.Id, later.Id, ofTarget.Id]);
            (await owner.GetAsync(Of(id, "/consents")))["items"].GetArrayLength().Should().Be(4, "three of before and the one of the merge");
            var check = await pharmacist.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/patients/{id}/allergy-checks", new { medicineIds = new[] { medicine, second } });
            check["patientId"].GetGuid().Should().Be(target);
            check["matches"].EnumerateArray().Select(m => m.GetProperty("allergyId").GetGuid()).Should().BeEquivalentTo([allergy, own]);
            check["unmatchedFreeTextAllergyCount"].GetInt32().Should().Be(1);
        }

        (await RowsAsync("patients.patient_access_logs", source)).Should().Be(before.Item3, "the person is logged under the patient who remains");
        var log = await owner.GetAsync(Of(target, "/access-logs?limit=100"));
        log["items"].EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).Should().HaveCount((int)await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_access_logs WHERE patient_id IN (@s, @t)", ("s", source), ("t", target)));

        // The next sale is for the target and needs the acknowledgement of both allergies; the source is refused and names the target.
        var refused = await SellAsync(drawer, source, Line(medicine), Accepted(medicine, allergy));
        (refused.Status, refused.Code, refused["survivingPatientId"].GetGuid()).Should().Be((422, "PATIENTS.PATIENT_MERGED", target));
        (await SellAsync(drawer, target, Line(medicine))).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");
        Completed(await SellAsync(drawer, target, Line(medicine), Accepted(medicine, allergy)));
        (await owner.RegisterAsync(new { patientId = source })).Code.Should().Be("PRESCRIPTIONS.PATIENT_INVALID");

        // Moved rows are still append-only, and cannot move to anybody else.
        foreach (var sql in new[] { "UPDATE patients.patient_notes SET text = 'x' WHERE patient_id = @t", "UPDATE patients.patient_notes SET patient_id = @s, merged_from_patient_id = @s WHERE patient_id = @t", "DELETE FROM patients.patient_consents WHERE patient_id = @t" })
        {
            await Pharmacy.Invoking(p => p.ExecuteAsync(sql, ("t", target), ("s", source))).Should().ThrowAsync<PostgresException>(sql).WithMessage("*append-only*");
        }
    }

    [Theory] // US-07-15-AC3, TS-07-098
    [InlineData("Granted", "Withdrawn", "Withdrawn", true)]
    [InlineData("Withdrawn", "Granted", "Withdrawn", true)]
    [InlineData("Granted", "Granted", "Granted", false)]
    [InlineData("Granted", null, "Withdrawn", true)]
    [InlineData(null, null, null, false)]
    public async Task The_most_restrictive_consent_counts(string? ofTarget, string? ofSource, string? expected, bool changed)
    {
        // The source is asked last once and first once, because the newest event of a purpose is the one that counts.
        foreach (var sourceFirst in new[] { true, false })
        {
            var older = await PersonAsync("Consent One", sourceFirst ? ofSource : ofTarget, sourceFirst ? ofSource : ofTarget);
            var newer = await PersonAsync("Consent Two", sourceFirst ? ofTarget : ofSource, sourceFirst ? ofTarget : ofSource);
            var (source, target) = sourceFirst ? (older, newer) : (newer, older);

            await OkAsync(MergeAsync(target, source));

            var consents = await Pharmacy.Owner.GetAsync(Of(target, "/consents"));
            consents["effective"].EnumerateObject().Select(e => e.Value.GetString()).Should().Equal(expected, expected);
            consents["items"].EnumerateArray().Count(e => e.Text("method") == "SystemMerge").Should().Be(changed ? 2 : 0);
            foreach (var id in new[] { source, target })
            {
                (await Pharmacy.Factory.Services.GetRequiredService<IPatientConsents>().GetNotificationConsentAsync(Pharmacy.OrganizationId, id, default)).Should().Be(expected);
            }

            (await Pharmacy.Owner.PostAsync(Of(target, "/conditions"), new { name = "Asthma" })).Status.Should().Be(expected == "Granted" ? 201 : 422);
        }
    }

    [Fact] // US-07-15-AC4 and its error scenarios, TS-07-099, VR-07-024
    public async Task Merges_that_make_no_sense_change_nothing()
    {
        var (a, b, gone) = (await PersonAsync("Person One"), await PersonAsync("Person Two"), await PersonAsync("Person Gone"));
        await OkAsync(MergeAsync(a, gone));
        var anonymized = await PersonAsync("Person Anonymous");
        await OkAsync(Pharmacy.Owner.PostAsync(Of(anonymized, "/anonymize"), new { confirmationCode = (await Pharmacy.Owner.GetAsync(Of(anonymized)))["patientCode"].GetString(), reason = "Asked for it" }, key: CashDrawer.NewKey()));
        var before = await Pharmacy.SnapshotAsync();

        var same = await MergeAsync(a, a, reason: "x");
        (same.Status, same.Code, same.FieldError("sourcePatientId"), same.FieldError("reason")).Should().Be((400, "COMMON.VALIDATION_FAILED", "PATIENTS.MERGE_SAME_PATIENT", "PATIENTS.REASON_REQUIRED"));
        (await MergeAsync(a, null)).FieldError("sourcePatientId").Should().Be("COMMON.REQUIRED");
        foreach (var (target, source) in new[] { (b, gone), (gone, b), (a, gone), (b, anonymized), (anonymized, b) })
        {
            var refused = await MergeAsync(target, source);
            (refused.Status, refused.Code).Should().Be((409, "PATIENTS.MERGE_NOT_ALLOWED"));
        }

        foreach (var (target, source) in new[] { (b, Guid.NewGuid()), (Guid.NewGuid(), b) })
        {
            (await MergeAsync(target, source)).Code.Should().Be("PATIENTS.NOT_FOUND");
        }

        (await Pharmacy.Owner.PostAsync(Of(a, "/merge"), new { sourcePatientId = b, reason = Reason })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await Pharmacy.SnapshotAsync()).Should().BeEquivalentTo(before);
    }

    [Theory] // US-07-15 error scenario "two active allergies", TS-07-099: an alert never gets weaker
    [InlineData("Severe", "Severe", true)]
    [InlineData("Severe", "Mild", true)]
    [InlineData("Mild", "Severe", false)]
    [InlineData("Mild", "Unknown", false)]
    public async Task Of_two_allergies_to_one_ingredient_the_more_serious_stays(string ofTarget, string ofSource, bool targetStays)
    {
        var (target, source, ingredient) = (await PersonAsync("Allergy One"), await PersonAsync("Allergy Two"), await Pharmacy.IngredientAsync());
        var (first, second) = (await AllergyAsync(target, ingredient, ofTarget), await AllergyAsync(source, ingredient, ofSource));

        await OkAsync(MergeAsync(target, source));

        var all = (await Pharmacy.Owner.GetAsync(Of(target, "/allergies?includeInactive=true")))["items"].EnumerateArray().ToDictionary(a => a.GetProperty("id").GetGuid());
        var (stays, goes) = targetStays ? (first, second) : (second, first);
        all[stays].Text("status").Should().Be("Active");
        (all[goes].Text("status"), all[goes].Text("statusReason")).Should().Be(("Inactive", "Duplicate after merge"));
    }

    [Fact] // US-07-15-AC5, TS-07-100 (CS-11)
    public async Task A_repeated_request_merges_once()
    {
        var (target, source, third, key) = (await PersonAsync("Repeat One"), await PersonAsync("Repeat Two"), await PersonAsync("Repeat Three"), CashDrawer.NewKey());

        var first = await OkAsync(MergeAsync(target, source, key: key));
        var again = await OkAsync(MergeAsync(target, source, key: key));
        var other = await MergeAsync(target, third, key: key);

        again.Text.Should().Be(first.Text);
        (other.Status, other.Code).Should().Be((422, "COMMON.IDEMPOTENCY_KEY_REUSED"));
        (await Pharmacy.AuditCountAsync("PATIENTS.MERGED", target)).Should().Be(1);
    }

    [Fact] // US-07-15-AC4, TS-07-101: the same source, opposite directions, and a ring of three
    public async Task Simultaneous_merges_never_lose_or_circle()
    {
        for (var round = 0; round < 5; round++)
        {
            var (a, b, c) = (await PersonAsync("Race One"), await PersonAsync("Race Two"), await PersonAsync("Race Three"));
            var allergies = new List<Guid>();
            foreach (var person in new[] { a, b, c }) allergies.Add(await AllergyAsync(person, null, text: $"Dust {person:N}"[..20]));

            var answers = await Task.WhenAll(MergeAsync(a, b), MergeAsync(b, a), MergeAsync(c, b), MergeAsync(b, c), MergeAsync(a, c), MergeAsync(c, a));

            answers.Where(r => r.Status != 200).Should().OnlyContain(r => r.Code == "PATIENTS.MERGE_NOT_ALLOWED");
            answers.Count(r => r.Status == 200).Should().BeInRange(1, 2);
            foreach (var person in new[] { a, b, c })
            {
                var view = await Pharmacy.Owner.GetAsync(Of(person));
                if (view["status"].GetString() == "Merged")
                {
                    (await Pharmacy.Owner.GetAsync(Of(view["mergedInto"].GetProperty("id").GetGuid())))["status"].GetString().Should().Be("Active", "nobody is merged into somebody who was merged");
                }
            }

            (await Pharmacy.ScalarAsync<long>("SELECT count(DISTINCT a.id) FROM patients.patient_allergies a JOIN patients.patients p ON p.id = a.patient_id WHERE a.id = ANY(@ids) AND p.status = 'Active'", ("ids", allergies.ToArray()))).Should().Be(3);
        }
    }

    [Fact] // US-07-15: A into B, then B into C
    public async Task A_chain_ends_at_the_patient_who_remains()
    {
        var (a, b, c) = (await PersonAsync("Chain First"), await PersonAsync("Chain Second"), await PersonAsync("Chain Third"));
        var (ingredient, drawer) = (await Pharmacy.IngredientAsync(), await Pharmacy.DrawerAsync());
        var medicine = await MedicineWithAsync(ingredient);
        var sale = Completed(await SellAsync(drawer, a, Line(medicine)));
        var note = await OkAsync(Pharmacy.Owner.PostAsync(Of(a, "/notes"), new { text = "Written for the first" }));
        await AllergyAsync(a, ingredient);

        await OkAsync(MergeAsync(b, a));
        await OkAsync(MergeAsync(c, b));

        foreach (var id in new[] { a, b, c })
        {
            Ids(await Pharmacy.Owner.GetAsync(Of(id, "/medication-history")), "saleId").Should().Equal(sale.Id);
            Ids(await Pharmacy.Owner.GetAsync(Of(id, "/notes"))).Should().Equal(note.Id);
        }

        (await Pharmacy.Owner.GetAsync(Of(a)))["mergedInto"].GetProperty("id").GetGuid().Should().Be(c);
        (await Pharmacy.Owner.GetAsync(Of(c)))["mergedRecords"].EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).Should().Equal(b, a);
        (await SellAsync(drawer, a, Line(medicine)))["survivingPatientId"].GetGuid().Should().Be(c);
        (await SellAsync(drawer, c, Line(medicine))).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");
        (await Pharmacy.ScalarAsync<Guid>("SELECT merged_from_patient_id FROM patients.patient_notes WHERE id = @n", ("n", note.Id))).Should().Be(a, "it says where the note was written");
    }

    [Fact] // US-07-15-AC2: prescriptions of the source are dispensed to the patient who remains, with the allergies of both
    public async Task A_prescription_of_the_source_can_still_be_used()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (source, target) = (await PersonAsync("Dispense Source"), await PersonAsync("Dispense Target"));
        var ingredient = await Pharmacy.IngredientAsync();
        var medicine = await MedicineWithAsync(ingredient, "Controlled");
        var allergy = await AllergyAsync(target, ingredient);
        var rx = await Pharmacy.VerifiedAsync(source, PrescriptionData.Item(medicine, 3));
        var draft = await Pharmacy.PrescriptionAsync(new { patientId = source });
        await OkAsync(MergeAsync(target, source));

        var cart = await OkAsync(pharmacist.User.GetAsync($"{Pharmacy.Prescriptions()}/{rx.Id}"));
        (cart["patientId"].GetGuid(), cart["patientName"].GetString()).Should().Be((target, "Dispense Target"));
        (await SellAsync(pharmacist, null, rx.Dispense(medicine))).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");
        (await SellAsync(pharmacist, source, rx.Dispense(medicine)))["survivingPatientId"].GetGuid().Should().Be(target);
        foreach (var chosen in new Guid?[] { null, target })
        {
            var sold = Completed(await SellAsync(pharmacist, chosen, rx.Dispense(medicine), Accepted(medicine, allergy)));
            sold["patient"].GetProperty("id").GetGuid().Should().Be(target);
            (await Pharmacy.ScalarAsync<string>("SELECT patient_id || ' ' || patient_name FROM prescriptions.controlled_medicine_register_entries WHERE sale_id = @s", ("s", sold.Id))).Should().Be($"{target} Dispense Target");
        }

        (await SellAsync(pharmacist, await PersonAsync("Somebody Else"), rx.Dispense(medicine))).LineError().Should().Be("PRESCRIPTIONS.PATIENT_MISMATCH");

        // Editing a draft with the patient that the page shows changes nothing about the patient.
        var shown = await Pharmacy.PrescriptionNowAsync(draft.Id);
        await OkAsync(Pharmacy.Owner.PatchAsync($"{Pharmacy.Prescriptions()}/{draft.Id}", new { patientId = shown["patientId"].GetGuid(), notes = "Called the clinic" }, shown.ETag));
        (await Pharmacy.ScalarAsync<Guid>("SELECT patient_id FROM prescriptions.prescriptions WHERE id = @p", ("p", draft.Id))).Should().Be(source);
    }

    [Fact] // US-07-15: a sale and a prescription that are being written at the moment of the merge
    public async Task Documents_written_during_a_merge_belong_to_the_person()
    {
        for (var round = 0; round < 5; round++)
        {
            var (source, target, medicine) = (await PersonAsync("Busy Source"), await PersonAsync("Busy Target"), await Pharmacy.InStockAsync(100));
            var drawers = await Task.WhenAll(Pharmacy.DrawerAsync(), Pharmacy.DrawerAsync(), Pharmacy.DrawerAsync());

            var sales = drawers.Select(d => SellAsync(d, source, Line(medicine))).ToList();
            var registered = Enumerable.Range(0, 3).Select(_ => Pharmacy.Owner.RegisterAsync(new { patientId = source })).ToList();
            var merged = await MergeAsync(target, source);
            var (sold, prescriptions) = (await Task.WhenAll(sales), await Task.WhenAll(registered));

            merged.Status.Should().Be(200, merged.Text);
            sold.Should().OnlyContain(s => s.Status == 201 || (s.Code == "PATIENTS.PATIENT_MERGED" && s["survivingPatientId"].GetGuid() == target));
            prescriptions.Should().OnlyContain(p => p.Status == 201 || p.Code == "PRESCRIPTIONS.PATIENT_INVALID");
            Ids(await Pharmacy.Owner.GetAsync(Of(target, "/purchase-history"))).Should().BeEquivalentTo(sold.Where(s => s.Status == 201).Select(s => s.Id));
            Ids(await Pharmacy.Owner.GetAsync(Of(target, "/prescriptions"))).Should().BeEquivalentTo(prescriptions.Where(p => p.Status == 201).Select(p => p.Id));
        }
    }

    [Fact] // US-07-15: an allergy that is being recorded for the source is never lost
    public async Task A_medical_change_during_the_merge_is_moved_or_refused()
    {
        var (source, target) = (await PersonAsync("Late Source"), await PersonAsync("Late Target"));
        Task<ApiResponse>? merge = null;
        await Db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT 1 FROM patients.patients WHERE id = @p FOR NO KEY UPDATE", ("p", source)); // as every medical change does
            merge = MergeAsync(target, source);
            await ((Task)merge).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            merge.IsCompleted.Should().BeFalse("the merge waits for the change");
            await s.ExecuteAsync("""
                INSERT INTO patients.patient_allergies (id, organization_id, patient_id, substance_text, severity, source, recorded_by, recorded_by_name, recorded_at, updated_by, updated_at)
                VALUES (gen_random_uuid(), @o, @p, 'Latex', 'Severe', 'PatientReported', @u, 'Test', now(), @u, now())
                """, ("o", Pharmacy.OrganizationId), ("p", source), ("u", Pharmacy.OwnerId));
            return Result.Success();
        });
        await OkAsync(merge!);

        (await Pharmacy.Owner.GetAsync(Of(target, "/allergies")))["items"].EnumerateArray().Select(a => a.Text("substanceText")).Should().Equal("Latex");
        foreach (var refused in new[]
        {
            await Pharmacy.Owner.PostAsync(Of(source, "/allergies"), new { substanceText = "Dye", severity = "Mild", source = "Document" }), await Pharmacy.Owner.PostAsync(Of(source, "/reactivate")),
            await Pharmacy.Owner.PostAsync(Of(source, "/consents"), new { purpose = "Notifications", status = "Granted", method = "Verbal" }),
            await Pharmacy.Owner.PostAsync(Of(source, "/anonymize"), new { confirmationCode = "PAT-000001", reason = "Asked for it" }, key: CashDrawer.NewKey()),
        })
        {
            (refused.Status, refused.Code, refused["survivingPatientId"].GetGuid()).Should().Be((422, "PATIENTS.PATIENT_MERGED", target));
        }
    }

    [Fact] // US-07-15-AC2 at the same moment: nobody ever reads a file whose allergies have just moved away
    public async Task A_reader_during_the_merge_sees_the_allergies()
    {
        for (var round = 0; round < 10; round++)
        {
            var (source, target) = (await PersonAsync("Read Source"), await PersonAsync("Read Target"));
            await AllergyAsync(source, null, text: "Latex");

            var reads = Enumerable.Range(0, 8).Select(_ => Pharmacy.Owner.GetAsync(Of(source, "/allergies"))).ToList();
            var merge = MergeAsync(target, source);
            reads.AddRange(Enumerable.Range(0, 8).Select(_ => Pharmacy.Owner.GetAsync(Of(source, "/allergies"))));

            await OkAsync(merge);
            foreach (var read in await Task.WhenAll(reads))
            {
                read.Status.Should().Be(200, read.Text);
                read["items"].GetArrayLength().Should().Be(1);
            }
        }
    }

    [Fact] // US-07-15-AC2, US-07-07-AC6: the approval that the check asks for is about the patient who remains
    public async Task The_approval_for_a_merged_patient_fits_the_sale_to_the_one_who_remains()
    {
        var (source, target, ingredient) = (await PersonAsync("Approve Source"), await PersonAsync("Approve Target"), await Pharmacy.IngredientAsync());
        var (medicine, drawer) = (await MedicineWithAsync(ingredient), await Pharmacy.DrawerAsync());
        var allergy = await AllergyAsync(source, ingredient);
        await OkAsync(MergeAsync(target, source));
        object body = new { medicineIds = new[] { medicine }, acknowledgements = new[] { Accepted(medicine, allergy) } };
        Task<ApiResponse> CheckAsync(Guid id) => drawer.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/patients/{id}/allergy-checks", body);

        (await CheckAsync(source))["requiredOverride"].Text("contextHash").Should().Be((await CheckAsync(target))["requiredOverride"].Text("contextHash"));
    }

    [Fact] // US-07-15 with US-07-02 and US-07-14: the old phone, name and code lead to the patient who remains
    public async Task A_merged_record_is_not_offered_but_finds_the_person()
    {
        var (oldPhone, phone) = (NewPhone(), NewPhone());
        var (source, target) = (await PersonAsync("Zeinab Oldname", phone: oldPhone), await PersonAsync("Zeinab Newname", phone: phone));
        var code = (await Pharmacy.Owner.GetAsync(Of(source)))["patientCode"].GetString();
        await OkAsync(MergeAsync(target, source));

        foreach (var query in new[] { $"phone={oldPhone}", $"phone={oldPhone[^8..]}", "q=oldname", $"code={code}", $"phone={phone}", "q=zeinab" })
        {
            Ids(await Pharmacy.Owner.GetAsync($"/api/v1/patients?{query}&includeInactive=true")).Should().Equal([target], query);
        }

        var again = await Pharmacy.Owner.PostAsync("/api/v1/patients", new { fullName = "Zeinab Oldname", mobilePhone = oldPhone });
        again.Code.Should().Be("PATIENTS.POSSIBLE_DUPLICATE");
        again["candidates"].EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().Equal(target);
        await Pharmacy.ExecuteAsync("UPDATE patients.patients SET mobile_phone_e164 = (SELECT mobile_phone_e164 FROM patients.patients WHERE id = @s) WHERE id = @t", ("s", source), ("t", target));
        (await Pharmacy.Owner.GetAsync("/api/v1/patients/duplicate-candidates?pageSize=100")).Text.Should().NotContain(source.ToString(), "a merged record is no candidate (US-07-14-AC4)");
    }

    [Fact] // US-07-15 with US-07-16, US-07-17 and US-07-13: copy, anonymization and national ID of the whole person
    public async Task The_copy_and_the_anonymization_cover_the_merged_records()
    {
        const string sourceNumber = "29001011234567", marker = "Qoraysha";
        await Pharmacy.SetAsync("/api/v1/settings/organization", "CollectNationalId", true);
        var (owner, target, drawer, medicine) = (Pharmacy.Owner, await PersonAsync("Copy Target"), await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100));
        var phone = NewPhone();
        var source = (await OkAsync(owner.PostAsync("/api/v1/patients", new { fullName = $"{marker} Source", mobilePhone = phone, email = $"{marker}@example.eg", nationalId = sourceNumber }))).Id;
        await OkAsync(owner.PostAsync(Of(source, "/consents"), new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal", note = $"{marker} agreed" }));
        await OkAsync(owner.PostAsync(Of(source, "/notes"), new { text = $"{marker} prefers syrups" }));
        var sale = Completed(await SellAsync(drawer, source, Line(medicine)));
        var rx = await Pharmacy.PrescriptionAsync(new { patientId = source });
        var early = await OkAsync(owner.PostAsync(Of(source, "/exports"), key: CashDrawer.NewKey()));
        await Pharmacy.RunExportsAsync();
        var waiting = await OkAsync(owner.PostAsync(Of(source, "/exports"), key: CashDrawer.NewKey()));
        await OkAsync(MergeAsync(target, source, reason: $"{marker} was registered twice"));

        // The number stays with its record, is shown there masked and can still be read in full.
        var shown = (await owner.GetAsync(Of(target)))["mergedRecords"][0];
        shown.Text("nationalIdMasked").Should().EndWith("4567").And.NotContain(sourceNumber);
        (await owner.PostAsync(Of(source, "/national-id/reveal")))["nationalId"].GetString().Should().Be(sourceNumber);

        // A copy that was asked for before the merge has the whole person, and so has a new one.
        var later = await OkAsync(owner.PostAsync(Of(source, "/exports"), key: CashDrawer.NewKey()));
        await Pharmacy.RunExportsAsync();
        var targetCode = (await owner.GetAsync(Of(target)))["patientCode"].GetString();
        foreach (var export in new[] { waiting.Id, later.Id })
        {
            var (content, name, _) = await owner.DownloadAsync(export);
            var file = JsonElement.Parse(content);
            name.Trim('"').Should().Be($"{targetCode}.json");
            file.GetProperty("demographics").Text("fullName").Should().Be("Copy Target");
            var record = file.GetProperty("mergedRecords").EnumerateArray().Should().ContainSingle().Subject;
            (record.Text("fullName"), record.Text("nationalId")).Should().Be(($"{marker} Source", sourceNumber));
            file.GetProperty("notes")[0].Text("text").Should().Be($"{marker} prefers syrups");
            file.GetProperty("medicationHistory")[0].Text("saleNumber").Should().Be(sale["invoiceNumber"].GetString());
            file.GetProperty("prescriptionLinks")[0].Text("number").Should().Be(rx["number"].GetString());
        }

        Task<ApiResponse> Anonymize(string reason) => owner.PostAsync(Of(target, "/anonymize"), new { confirmationCode = targetCode, reason }, key: CashDrawer.NewKey());
        await Pharmacy.SetStatusAsync(rx.Id, "Verified");
        (await Anonymize("Patient erasure request"))["blockingReasons"][0].GetString().Should().Be("ActivePrescription", "the prescription of the source counts");
        await Pharmacy.SetStatusAsync(rx.Id, "Cancelled");
        (await Anonymize($"Called from {phone}")).FieldError("reason").Should().Be("PATIENTS.REASON_NAMES_PATIENT");

        await OkAsync(Anonymize("Patient erasure request"));

        (await PatientPrivacyTests.LeftoversAsync(Pharmacy, marker, phone[1..], sourceNumber)).Should().BeEmpty();
        (await owner.GetAsync($"/api/v1/exports/{early.Id}/file")).Code.Should().Be("EXPORTS.EXPIRED", "the copy of the source from before the merge is deleted too");
        (await owner.GetAsync(Pharmacy.Url($"/{sale.Id}")))["patient"].Text("fullName").Should().Be("Anonymized patient");
        var old = await owner.GetAsync(Of(source));
        (old["status"].GetString(), old["fullName"].GetString(), old["mergedInto"].GetProperty("id").GetGuid()).Should().Be(("Merged", "Anonymized patient", target));
        await Pharmacy.SetAsync("/api/v1/settings/organization", "CollectNationalId", false);
    }

    [Fact] // US-07-15-AC6, TS-07-102
    public async Task Only_the_owner_merges()
    {
        var (a, b) = (await PersonAsync("Denied One"), await PersonAsync("Denied Two"));
        foreach (var role in new[] { SystemRoles.Manager, SystemRoles.Pharmacist, SystemRoles.Cashier })
        {
            var denied = await MergeAsync(a, b, by: await Pharmacy.UserAsync(role));
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), role);
        }

        (await Pharmacy.Owner.GetAsync(Of(b)))["status"].GetString().Should().Be("Active");
    }

    [Fact] // US-07-15-AC1 "in one transaction", CS-10; a deadlock is tried again
    public async Task A_failure_leaves_everything_as_it_was()
    {
        var (target, source) = (await PersonAsync("Fault Target", notifications: "Granted"), await PersonAsync("Fault Source"));
        await AllergyAsync(source, null, text: "Latex");
        await OkAsync(Pharmacy.Owner.PostAsync(Of(source, "/notes"), new { text = "Prefers syrups" }));
        Task<string> StateAsync() => Pharmacy.ScalarAsync<string>("""
            SELECT (SELECT string_agg(p::text, '|' ORDER BY id) FROM patients.patients p WHERE id IN (@s, @t)) || (SELECT string_agg(c::text, '|' ORDER BY id) FROM patients.patient_consents c WHERE patient_id IN (@s, @t))
                || (SELECT string_agg(a::text, '|' ORDER BY id) FROM patients.patient_allergies a WHERE patient_id = @s) || (SELECT string_agg(n::text, '|' ORDER BY id) FROM patients.patient_notes n WHERE patient_id = @s)
            """, ("s", source), ("t", target));
        var before = await StateAsync();

        await Pharmacy.AssertNoTraceAsync(["patients.patients", "patients.patient_allergies", "patients.patient_notes", "patients.patient_consents", "platform.idempotency_records", "platform.audit_logs"], () => OkAsync(MergeAsync(target, source)));

        (await StateAsync()).Should().Be(before);
        await Pharmacy.DuringAsync("patients.patient_notes", Faults.Deadlock(2), () => OkAsync(MergeAsync(target, source)));
        (await Pharmacy.AuditCountAsync("PATIENTS.MERGED", target)).Should().Be(1);
    }
}
