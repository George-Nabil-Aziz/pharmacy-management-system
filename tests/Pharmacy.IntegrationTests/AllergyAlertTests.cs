using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Allergy alerts of prescriptions, and how they meet the alerts of the sale (US-08-17).</summary>
public sealed class AllergyAlertTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    private const string Organization = "/api/v1/settings/organization";
    private const string Reason = "Confirmed with patient: intolerance zzsecret";

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await Pharmacy.AssertDispensingAsync();
        await base.DisposeAsync();
    }

    private string AlertsUrl(Guid rx) => $"{Pharmacy.Prescriptions()}/{rx}/alerts";

    private Task<ApiResponse> OverrideAsync(TestUser user, Guid rx, JsonElement alert, string? reason = Reason, string? key = null)
        => user.PostAsync($"{Pharmacy.Prescriptions()}/{rx}/alert-overrides", new { alertType = "Allergy", alertKey = key ?? alert.Text("alertKey"), itemId = alert.GetProperty("itemId").GetGuid(), reason });

    private async Task<ApiResponse> VerifyAsync(TestUser user, Guid rx)
    {
        var now = await Pharmacy.PrescriptionNowAsync(rx);
        return await user.PostAsync($"{Pharmacy.Prescriptions()}/{rx}/verify", new
        {
            checklistVersion = 1, checklist = new { prescriberAndDateLegible = true, patientIdentityMatches = true, attachmentMatchesItems = true },
            itemAcknowledgements = now["items"].EnumerateArray().Select(i => new { itemId = i.GetProperty("id").GetGuid(), verified = true }),
        }, now.ETag);
    }

    private async Task<ApiResponse> WaitingAsync(Guid? patientId, params Guid[] medicines)
    {
        var rx = await Pharmacy.PrescriptionAsync(new { patientId, items = medicines.Select(m => PrescriptionData.Item(m, 3)) });
        await Pharmacy.SetStatusAsync(rx.Id, "PendingVerification");
        return await Pharmacy.PrescriptionNowAsync(rx.Id);
    }

    private Task<ApiResponse> DispenseAsync(CashDrawer drawer, ApiResponse rx, Guid medicine, object[]? acknowledgements = null, object[]? more = null, string? key = null)
        => drawer.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, lines = new[] { rx.Dispense(medicine) }.Concat(more ?? []), payments = new[] { Cash(10 + (10 * (more?.Length ?? 0))) }, expectedTotal = 10 + (10 * (more?.Length ?? 0)), allergyAcknowledgements = acknowledgements,
        }, key: key ?? CashDrawer.NewKey());

    private Task<string> StoredAsync(Guid sale) => Pharmacy.ScalarAsync<string>("""
        SELECT COALESCE(string_agg(concat_ws('|', reason_code, reason_text, acknowledged_by), ',' ORDER BY reason_code, acknowledged_at), '') FROM patients.allergy_alert_acknowledgements WHERE sale_id = @s
        """, ("s", sale));

    [Fact] // US-08-17-AC1, AC2, AC3, TS-08-098, TS-08-099, TS-08-100
    public async Task An_alert_is_shown_acknowledged_once_and_then_the_prescription_is_verified_and_dispensed()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (patient, medicine, allergy) = await Pharmacy.AllergicAsync();
        var rx = await WaitingAsync(patient, medicine, await Pharmacy.InStockAsync(10));

        var shown = await pharmacist.User.GetAsync(AlertsUrl(rx.Id));

        shown.Status.Should().Be(200, shown.Text);
        shown["status"].GetString().Should().Be("Checked");
        shown["disclaimer"].GetString().Should().Be("Decision support only. Information depends on recorded patient data and may be incomplete. The pharmacist remains responsible for the dispensing decision.");
        var alert = shown["alerts"].EnumerateArray().Should().ContainSingle().Subject;
        (alert.Text("type"), alert.GetProperty("itemId").GetGuid(), alert.Text("matchBasis"), alert.Text("severity"), alert.IsNull("acknowledgement")).Should().Be(("Allergy", rx.ItemId(), "ActiveIngredient", "Severe", true));
        alert.Text("allergenDescription").Should().NotBeNullOrEmpty();
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_access_logs WHERE patient_id = @p AND access_type = 'AllergyCheck'", ("p", patient))).Should().Be(1);

        var refused = await VerifyAsync(pharmacist.User, rx.Id);
        (refused.Status, refused.Code).Should().Be((422, "PRESCRIPTIONS.ALERT_OVERRIDE_REQUIRED"), refused.Text);
        refused["alerts"].GetArrayLength().Should().Be(1);
        (await Pharmacy.PrescriptionNowAsync(rx.Id))["status"].GetString().Should().Be("PendingVerification");

        var given = await OverrideAsync(pharmacist.User, rx.Id, alert);
        given.Status.Should().Be(201, given.Text);
        given["alerts"][0].GetProperty("acknowledgement").Text("reason").Should().Be(Reason);
        (await OverrideAsync(await Pharmacy.UserAsync(SystemRoles.Pharmacist), rx.Id, alert, "Another reason, too late"))["alerts"][0].GetProperty("acknowledgement").Text("reason").Should().Be(Reason, "the first one counts");
        (await Pharmacy.ScalarAsync<string>("SELECT concat_ws('|', overridden_by, reason) FROM prescriptions.prescription_alert_overrides WHERE prescription_id = @p", ("p", rx.Id))).Should().Be($"{pharmacist.User.Id}|{Reason}");
        (await Pharmacy.AuditCountAsync("PRESCRIPTIONS.ALERT_OVERRIDDEN", rx.Id)).Should().Be(1);
        (await Pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.ALERT_OVERRIDDEN' AND entity_id = @p", ("p", rx.Id))).Should().NotContain("zzsecret");

        (await VerifyAsync(pharmacist.User, rx.Id)).Status.Should().Be(200);
        var context = await pharmacist.User.GetAsync(Pharmacy.ContextUrl(rx.Id));
        context["alerts"][0].GetProperty("acknowledgement").Text("by").Should().Be("Test PHARMACIST");
        context["allergyCheck"].GetString().Should().Be("Checked");

        // The sale does not ask again, and keeps who acknowledged it and why.
        var check = await pharmacist.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/patients/{patient}/allergy-checks", new { medicineIds = new[] { medicine }, prescriptionItemIds = new[] { rx.ItemId() } });
        check["acknowledgedOnPrescription"].EnumerateArray().Select(a => (a.GetProperty("medicineId").GetGuid(), a.GetProperty("allergyId").GetGuid())).Should().Equal((medicine, allergy));
        var sold = Completed(await DispenseAsync(pharmacist, rx, medicine));
        (await StoredAsync(sold.Id)).Should().Be($"Other|{Reason}|{pharmacist.User.Id}");
    }

    [Fact] // US-08-17-AC3: one alert is asked once in a sale, whoever sells and on however many lines
    public async Task What_a_pharmacist_acknowledged_needs_nothing_more_at_the_counter()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var seller = await CashDrawer.OpenAsync(await Pharmacy.CustomUserAsync("sales.pos.sell", "sales.cash-sessions.open-close", "prescriptions.dispense"));
        var (patient, medicine, _) = await Pharmacy.AllergicAsync();
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));
        (await DispenseAsync(seller, rx, medicine)).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");

        await OverrideAsync(pharmacist, rx.Id, (await pharmacist.GetAsync(AlertsUrl(rx.Id)))["alerts"][0]);

        var check = await seller.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/patients/{patient}/allergy-checks", new { medicineIds = new[] { medicine }, prescriptionItemIds = new[] { rx.ItemId() } });
        (check["requiredOverride"].ValueKind, check["acknowledgedOnPrescription"].GetArrayLength()).Should().Be((JsonValueKind.Null, 1));
        var sold = Completed(await DispenseAsync(seller, rx, medicine, more: [Line(medicine)]));
        (await StoredAsync(sold.Id)).Should().Be($"Other|{Reason}|{pharmacist.Id},Other|{Reason}|{pharmacist.Id}", "the same medicine is on two lines");

        // Without the prescription in the cart the acknowledgement says nothing.
        (await seller.User.PostAsync(Pharmacy.Url(), new { cashSessionId = seller.Id, lines = new[] { Line(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10, patientId = patient }, key: CashDrawer.NewKey()))
            .Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");
    }

    [Fact] // US-08-17 edge case: a new allergy is a new alert; the POS asks for this one only
    public async Task A_new_allergy_needs_a_new_acknowledgement()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (first, second) = (await Pharmacy.IngredientAsync(), await Pharmacy.IngredientAsync());
        var (patient, medicine) = (await Pharmacy.ConsentingPatientAsync(), await Pharmacy.MedicineWithAsync(first, second));
        await Pharmacy.AllergyAsync(patient, first);
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));
        await OverrideAsync(pharmacist.User, rx.Id, (await pharmacist.User.GetAsync(AlertsUrl(rx.Id)))["alerts"][0]);

        var added = await Pharmacy.AllergyAsync(patient, second);

        (await pharmacist.User.GetAsync(AlertsUrl(rx.Id)))["alerts"].EnumerateArray().Count(a => a.IsNull("acknowledgement")).Should().Be(1);
        var refused = await DispenseAsync(pharmacist, rx, medicine);
        refused["matches"].EnumerateArray().Select(m => m.GetProperty("allergyId").GetGuid()).Should().Equal(added);
        var sold = Completed(await DispenseAsync(pharmacist, rx, medicine, [new { medicineId = medicine, allergyId = added, reasonCode = "PrescriberConfirmed" }]));
        (await StoredAsync(sold.Id)).Should().Be($"Other|{Reason}|{pharmacist.User.Id},PrescriberConfirmed|{pharmacist.User.Id}");
    }

    [Fact] // US-08-17 edge case: an acknowledgement is about the allergy as it was
    public async Task A_changed_allergy_is_an_open_alert_again_at_the_prescription_and_at_the_counter()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (patient, medicine, allergy) = await Pharmacy.AllergicAsync();
        var rx = await WaitingAsync(patient, medicine);
        async Task<JsonElement> AlertAsync() => (await pharmacist.User.GetAsync(AlertsUrl(rx.Id)))["alerts"][0];
        await OverrideAsync(pharmacist.User, rx.Id, await AlertAsync());
        var url = $"/api/v1/patients/{patient}/allergies";
        var stored = (await Pharmacy.Owner.GetAsync(url))["items"][0];
        var changed = await Pharmacy.Owner.PutAsync($"{url}/{allergy}", new { severity = "Mild", source = "PatientReported", reaction = "Anaphylaxis" }, stored.Text("eTag"));
        changed.Status.Should().Be(200, changed.Text);

        (await AlertAsync()).IsNull("acknowledgement").Should().BeTrue();
        (await VerifyAsync(pharmacist.User, rx.Id)).Code.Should().Be("PRESCRIPTIONS.ALERT_OVERRIDE_REQUIRED");
        await Pharmacy.SetStatusAsync(rx.Id, "Verified");
        var check = await pharmacist.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/patients/{patient}/allergy-checks", new { medicineIds = new[] { medicine }, prescriptionItemIds = new[] { rx.ItemId() } });
        check["acknowledgedOnPrescription"].GetArrayLength().Should().Be(0);
        (await DispenseAsync(pharmacist, rx, medicine)).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");

        // Acknowledged again as it is now, it counts again; the first acknowledgement stays stored.
        (await OverrideAsync(pharmacist.User, rx.Id, await AlertAsync(), "The new reaction was discussed with her")).Status.Should().Be(201);
        var sold = Completed(await DispenseAsync(pharmacist, rx, medicine));
        (await StoredAsync(sold.Id)).Should().Be($"Other|The new reaction was discussed with her|{pharmacist.User.Id}");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescription_alert_overrides WHERE prescription_id = @p", ("p", rx.Id))).Should().Be(2);
    }

    [Fact] // US-07-05: the reason is medical free text
    public async Task Without_the_permission_for_medical_data_the_reason_is_hidden()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var helper = await Pharmacy.CustomUserAsync("prescriptions.dispense", "prescriptions.prescriptions.verify");
        var (patient, medicine, _) = await Pharmacy.AllergicAsync();
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));
        await OverrideAsync(pharmacist, rx.Id, (await pharmacist.GetAsync(AlertsUrl(rx.Id)))["alerts"][0]);

        foreach (var answer in new[] { await helper.GetAsync(AlertsUrl(rx.Id)), await helper.GetAsync(Pharmacy.ContextUrl(rx.Id)) })
        {
            answer.Status.Should().Be(200, answer.Text);
            var given = answer["alerts"][0].GetProperty("acknowledgement");
            (given.IsNull("reason"), given.Text("by"), answer.Text.Contains("zzsecret", StringComparison.Ordinal)).Should().Be((true, "Test PHARMACIST", false));
        }
    }

    [Fact] // BR-07-010: a pharmacy that blocks such sales blocks them also for an acknowledged prescription
    public async Task Block_stops_the_sale_in_spite_of_an_acknowledgement()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (patient, medicine, _) = await Pharmacy.AllergicAsync();
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));
        await Pharmacy.SetAsync(Organization, "AllergyAlertMode", "Block");
        try
        {
            var shown = await pharmacist.User.GetAsync(AlertsUrl(rx.Id));
            shown["mode"].GetString().Should().Be("Block");
            (await OverrideAsync(pharmacist.User, rx.Id, shown["alerts"][0])).Status.Should().Be(201);

            (await DispenseAsync(pharmacist, rx, medicine)).Code.Should().Be("PATIENTS.ALLERGY_BLOCKED");
        }
        finally
        {
            await Pharmacy.SetAsync(Organization, "AllergyAlertMode", "Warn");
        }
    }

    [Fact] // US-08-17-AC4, TS-08-101
    public async Task A_short_reason_an_unknown_alert_and_a_cashier_are_refused()
    {
        var (pharmacist, cashier) = (await Pharmacy.UserAsync(SystemRoles.Pharmacist), await Pharmacy.UserAsync(SystemRoles.Cashier));
        var (patient, medicine, _) = await Pharmacy.AllergicAsync();
        var rx = await WaitingAsync(patient, medicine);
        var alert = (await pharmacist.GetAsync(AlertsUrl(rx.Id)))["alerts"][0];

        var tooShort = await OverrideAsync(pharmacist, rx.Id, alert, "ok");
        (tooShort.Status, tooShort.Code, tooShort["errors"].GetProperty("reason")[0].GetString()).Should().Be((422, "PRESCRIPTIONS.OVERRIDE_REASON_REQUIRED", "PRESCRIPTIONS.OVERRIDE_REASON_REQUIRED"));
        (await OverrideAsync(pharmacist, rx.Id, alert, new string('x', 501))).Code.Should().Be("PRESCRIPTIONS.OVERRIDE_REASON_REQUIRED");
        (await OverrideAsync(pharmacist, rx.Id, alert, key: $"{medicine}:{Guid.NewGuid()}")).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
        (await pharmacist.PostAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/alert-overrides", new { alertType = "Interaction" })).FieldError("alertType").Should().Be("COMMON.VALUE_INVALID");
        foreach (var denied in new[] { await OverrideAsync(cashier, rx.Id, alert), await cashier.GetAsync(AlertsUrl(rx.Id)) })
        {
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        }

        await Pharmacy.SetStatusAsync(rx.Id, "Cancelled");
        (await OverrideAsync(pharmacist, rx.Id, alert)).Code.Should().Be("PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM prescriptions.prescription_alert_overrides WHERE prescription_id = @p", ("p", rx.Id))).Should().Be(0);
    }

    [Fact] // US-08-17 error scenario and edge case: no patient, or a check that is not possible, does not block the verification
    public async Task Without_a_check_the_verification_goes_on_and_says_so()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(10);
        var anonymous = await WaitingAsync(null, medicine);
        (await pharmacist.GetAsync(AlertsUrl(anonymous.Id)))["status"].GetString().Should().Be("NoPatient");
        (await VerifyAsync(pharmacist, anonymous.Id)).Status.Should().Be(200);

        var (patient, risky, _) = await Pharmacy.AllergicAsync();
        var rx = await WaitingAsync(patient, risky);
        await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_allergies RENAME TO patient_allergies_gone");
        try
        {
            (await pharmacist.GetAsync(AlertsUrl(rx.Id)))["status"].GetString().Should().Be("Unavailable");
            (await VerifyAsync(pharmacist, rx.Id)).Status.Should().Be(200);
        }
        finally
        {
            await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_allergies_gone RENAME TO patient_allergies");
        }

        (await Pharmacy.AuditCountAsync("PRESCRIPTIONS.ALLERGY_CHECK_UNAVAILABLE", rx.Id)).Should().Be(1);
        (await Pharmacy.AuditCountAsync("PRESCRIPTIONS.ALLERGY_CHECK_UNAVAILABLE", anonymous.Id)).Should().Be(0);
    }

    [Fact] // BR-G-29: the alerts are medical data and fail closed
    public async Task Without_the_access_log_no_alert_is_shown()
    {
        var (patient, medicine, _) = await Pharmacy.AllergicAsync();
        var rx = await WaitingAsync(patient, medicine);
        await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            var refused = await Pharmacy.Owner.GetAsync(AlertsUrl(rx.Id));
            (refused.Status, refused.Code).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE"));
        }
        finally
        {
            await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }
    }

    [Fact] // US-07-17: the reason is a text about the patient; everything else stays
    public async Task The_anonymization_clears_the_reason_only()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var (patient, medicine, _) = await Pharmacy.AllergicAsync();
        var rx = await WaitingAsync(patient, medicine);
        await OverrideAsync(pharmacist, rx.Id, (await pharmacist.GetAsync(AlertsUrl(rx.Id)))["alerts"][0]);
        await Pharmacy.SetStatusAsync(rx.Id, "Cancelled");
        var code = await Pharmacy.ScalarAsync<string>("SELECT patient_code FROM patients.patients WHERE id = @p", ("p", patient));

        var done = await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/anonymize", new { confirmationCode = code, reason = "The person asked for it" }, key: CashDrawer.NewKey());

        done.Status.Should().Be(200, done.Text);
        (await Pharmacy.ScalarAsync<string>("SELECT reason || '|' || overridden_by FROM prescriptions.prescription_alert_overrides WHERE prescription_id = @p", ("p", rx.Id))).Should().Be($"|{pharmacist.Id}");
        foreach (var sql in new[] { "UPDATE prescriptions.prescription_alert_overrides SET reason = 'changed'", "DELETE FROM prescriptions.prescription_alert_overrides" })
        {
            await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql)).Should().ThrowAsync<Npgsql.PostgresException>();
        }
    }
}

internal static class AllergyData
{
    public static async Task<Guid> ConsentingPatientAsync(this TestPharmacy pharmacy, string name = "Mona Adel")
    {
        var patient = await pharmacy.PatientAsync(name);
        (await pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" })).Status.Should().Be(201);
        return patient;
    }

    public static async Task<Guid> AllergyAsync(this TestPharmacy pharmacy, Guid patient, Guid ingredient)
    {
        var added = await pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/allergies", new { activeIngredientId = ingredient, severity = "Severe", source = "PatientReported" });
        added.Status.Should().Be(201, added.Text);
        return added.Id;
    }

    /// <summary>A medicine in stock with these ingredients, 10.00 for a pack of 10.</summary>
    public static async Task<Guid> MedicineWithAsync(this TestPharmacy pharmacy, params Guid[] ingredients)
    {
        var medicine = await pharmacy.InStockAsync(1000);
        var url = $"{CatalogData.Medicines}/{medicine}";
        var set = await pharmacy.Owner.PutAsync($"{url}/ingredients", ingredients.Select((i, n) => new { activeIngredientId = i, strengthValue = 100, strengthUnit = "mg", sortOrder = n + 1 }).ToArray(), (await pharmacy.Owner.GetAsync(url)).ETag);
        set.Status.Should().Be(200, set.Text);
        return medicine;
    }

    /// <summary>A patient who is allergic to the ingredient of a medicine in stock.</summary>
    public static async Task<(Guid Patient, Guid Medicine, Guid Allergy)> AllergicAsync(this TestPharmacy pharmacy)
    {
        var (patient, ingredient) = (await pharmacy.ConsentingPatientAsync(), await pharmacy.IngredientAsync());
        return (patient, await pharmacy.MedicineWithAsync(ingredient), await pharmacy.AllergyAsync(patient, ingredient));
    }
}
