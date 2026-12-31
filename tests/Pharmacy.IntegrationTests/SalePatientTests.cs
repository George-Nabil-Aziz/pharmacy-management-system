using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Patients.Contracts;
using Xunit.Abstractions;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The patient of a sale and the allergy alerts (US-07-06, US-07-07, US-06-25).</summary>
public sealed class SalePatientTests(TestPharmacy pharmacy, ITestOutputHelper output) : InventoryTest(pharmacy), IAsyncLifetime
{
    private const string Organization = "/api/v1/settings/organization";
    private const string Reaction = "Swollen face zzsecret";

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private string CheckUrl(Guid patient, Guid? branch = null) => $"/api/v1/branches/{branch ?? Pharmacy.BranchId}/patients/{patient}/allergy-checks";

    private async Task<Guid> PatientWithConsentAsync(string name = "Mona Adel")
    {
        var patient = await Pharmacy.PatientAsync(name);
        (await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" })).Status.Should().Be(201);
        return patient;
    }

    private async Task<Guid> AllergyAsync(Guid patient, Guid? ingredient, string? text = null)
    {
        var added = await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/allergies", new { activeIngredientId = ingredient, substanceText = text, reaction = Reaction, severity = "Severe", source = "PatientReported" });
        added.Status.Should().Be(201, added.Text);
        return added.Id;
    }

    private async Task<Guid> MedicineWithAsync(params Guid[] ingredients)
    {
        var medicine = await Pharmacy.InStockAsync(1000);
        var url = $"{CatalogData.Medicines}/{medicine}";
        var set = await Pharmacy.Owner.PutAsync($"{url}/ingredients", ingredients.Select((i, n) => new { activeIngredientId = i, strengthValue = 100, strengthUnit = "mg", sortOrder = n + 1 }).ToArray(), (await Pharmacy.Owner.GetAsync(url)).ETag);
        set.Status.Should().Be(200, set.Text);
        return medicine;
    }

    /// <summary>A patient who is allergic to the ingredient of a medicine in stock.</summary>
    private async Task<(Guid Patient, Guid Medicine, Guid Allergy, Guid Ingredient)> AllergicAsync()
    {
        var (patient, ingredient) = (await PatientWithConsentAsync(), await Pharmacy.IngredientAsync());
        return (patient, await MedicineWithAsync(ingredient), await AllergyAsync(patient, ingredient), ingredient);
    }

    private static object Accepted(Guid medicineId, Guid allergyId, string? reasonCode = "PrescriberConfirmed", string? reasonText = null) => new { medicineId, allergyId, reasonCode, reasonText };

    private Task<ApiResponse> SellToAsync(CashDrawer drawer, Guid? patientId, decimal total, object[] lines, object[]? acknowledgements = null, Guid? overrideId = null, string? key = null)
        => drawer.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, lines, payments = new[] { Cash(total) }, expectedTotal = total, patientId, allergyAcknowledgements = acknowledgements, allergyOverrideId = overrideId,
        }, key: key ?? CashDrawer.NewKey());

    private Task<long> CountAsync(string table) => Pharmacy.ScalarAsync<long>($"SELECT count(*) FROM {table}");

    private Task<long> ChecksAsync(Guid patient) => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM patients.patient_access_logs WHERE patient_id = @p AND access_type = 'AllergyCheck'", ("p", patient));

    /// <summary>Nothing of a sale stays: only the access log knows that somebody saw an alert.</summary>
    private async Task<ApiResponse> NotSoldAsync(int status, string code, Func<Task<ApiResponse>> sale)
    {
        string[] tables = ["sales.sales", "sales.payments", "sales.cash_movements", "inventory.stock_movements", "patients.allergy_alert_acknowledgements", "platform.idempotency_records"];
        var before = new List<long>();
        foreach (var table in tables) before.Add(await CountAsync(table));

        var refused = await sale();

        (refused.Status, refused.Code).Should().Be((status, code), refused.Text);
        var after = new List<long>();
        foreach (var table in tables) after.Add(await CountAsync(table));
        after.Should().Equal(before);
        refused.Text.Should().NotContain("zzsecret").And.NotContain("Severe", "errors never contain medical detail");
        return refused;
    }

    [Fact] // US-07-06-AC1, US-06-25-AC1, TS-07-040, TS-06-149 (the server side)
    public async Task A_sale_keeps_its_patient()
    {
        var (drawer, patient, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.PatientAsync("Mona Linked"), await Pharmacy.InStockAsync(100));
        var found = await drawer.User.GetAsync("/api/v1/patients?phone=01012345678");
        found["items"].EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().Contain(patient, found.Text);

        var sold = Completed(await SellToAsync(drawer, patient, 10, [Line(medicine)]));
        await drawer.SoldAsync(10, Line(medicine));

        (sold["patient"].GetProperty("id").GetGuid(), sold["patient"].Text("fullName")).Should().Be((patient, "Mona Linked"));
        var history = await Pharmacy.Owner.GetAsync(Pharmacy.Url($"?patientId={patient}"));
        history["items"].EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Equal(sold.Id);
        var printed = await drawer.User.PostAsync(Pharmacy.Url($"/{sold.Id}/prints"), new { }, key: CashDrawer.NewKey());
        printed["sale"].GetProperty("patient").EnumerateObject().Select(p => p.Name).Should().Equal(["id", "fullName"], "a receipt shows the name only");
        (await ChecksAsync(patient)).Should().Be(1, "the allergies were read for the sale");
    }

    [Fact] // US-07-06-AC2, US-06-25-AC2, TS-07-041, TS-06-150
    public async Task A_cashier_creates_a_patient_with_name_and_phone()
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100));

        var created = await drawer.User.PostAsync("/api/v1/patients", new { fullName = "Mona Adel", mobilePhone = "01112223334" });

        created.Status.Should().Be(201, created.Text);
        created.Body.Text("patientCode").Should().NotBeNullOrEmpty();
        Completed(await SellToAsync(drawer, created.Id, 10, [Line(medicine)]));
    }

    [Fact] // US-07-06-AC5, US-06-25-AC2, TS-07-044: no selling role lacks the permission, so another role shows the refusal
    public async Task Creating_a_patient_needs_the_permission_and_selling_needs_no_patient()
    {
        var keeper = await Pharmacy.UserAsync(SystemRoles.Inventory);

        var refused = await keeper.PostAsync("/api/v1/patients", new { fullName = "Mona Adel", mobilePhone = "01112223334" });

        (refused.Status, refused.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await (await Pharmacy.DrawerAsync()).SoldAsync(10, Line(await Pharmacy.InStockAsync(10))))["patient"].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory] // US-07-06-AC3, AC4, AC6, TS-07-042, TS-07-043: a merge names the patient who remains
    [InlineData("Inactive", 422, "PATIENTS.PATIENT_INACTIVE")]
    [InlineData("Merged", 422, "PATIENTS.PATIENT_MERGED")]
    [InlineData("Anonymized", 422, "PATIENTS.PATIENT_ANONYMIZED")]
    [InlineData(null, 404, "PATIENTS.NOT_FOUND")]
    public async Task Only_an_active_patient_can_be_linked(string? state, int status, string code)
    {
        var (drawer, medicine, patient) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100), state is null ? Guid.NewGuid() : await Pharmacy.PatientAsync());
        var remains = state is null ? null : await Pharmacy.SetPatientStatusAsync(patient, state);

        var refused = await NotSoldAsync(status, code, () => SellToAsync(drawer, patient, 10, [Line(medicine)]));

        if (remains is { } survivor) refused["survivingPatientId"].GetGuid().Should().Be(survivor);
    }

    [Fact] // US-07-07-AC1, AC2, AC3, AC4, US-06-25-AC3, AC4, TS-07-046, TS-07-048, TS-07-049, TS-06-151, TS-06-152
    public async Task The_check_names_the_ingredient_and_shows_detail_only_to_readers_of_medical_data()
    {
        var (amoxicillin, clavulanic, ampicillin) = (await Pharmacy.IngredientAsync(), await Pharmacy.IngredientAsync(), await Pharmacy.IngredientAsync());
        var (combined, related, unknown) = (await MedicineWithAsync(amoxicillin, clavulanic), await MedicineWithAsync(ampicillin), await Pharmacy.InStockAsync(10));
        var patient = await PatientWithConsentAsync();
        var allergy = await AllergyAsync(patient, amoxicillin);
        await AllergyAsync(patient, null, "Penicillin family");
        var (pharmacist, cashier) = (await Pharmacy.UserAsync(SystemRoles.Pharmacist), await Pharmacy.UserAsync(SystemRoles.Cashier));
        var body = new { medicineIds = new[] { combined, related, unknown } };

        var full = await pharmacist.PostAsync(CheckUrl(patient), body);

        full.Status.Should().Be(200, full.Text);
        var match = full["matches"].EnumerateArray().Should().ContainSingle().Subject;
        (match.GetProperty("medicineId").GetGuid(), match.GetProperty("allergyId").GetGuid(), match.GetProperty("activeIngredientId").GetGuid()).Should().Be((combined, allergy, amoxicillin));
        (match.Text("severity"), match.Text("reaction"), match.GetProperty("detailRestricted").GetBoolean()).Should().Be(("Severe", Reaction, false));
        (full["unmatchedFreeTextAllergyCount"].GetInt32(), full.Body.Text("allergyStatus"), full.Body.Text("mode"), full["canAcknowledge"].GetBoolean()).Should().Be((1, "HasAllergies", "Warn", true));
        full["medicinesWithoutIngredients"].EnumerateArray().Select(m => m.GetGuid()).Should().Equal(unknown);
        full.Body.Text("disclaimer").Should().StartWith("Decision support only");
        (await ChecksAsync(patient)).Should().Be(1);

        var restricted = await cashier.PostAsync(CheckUrl(patient), body);
        var hidden = restricted["matches"][0];
        (hidden.IsNull("severity"), hidden.IsNull("reaction"), hidden.GetProperty("detailRestricted").GetBoolean(), restricted["canAcknowledge"].GetBoolean()).Should().Be((true, true, true, false));
        hidden.Text("ingredientNameEn").Should().NotBeNullOrEmpty();
        (await ChecksAsync(patient)).Should().Be(2);
    }

    [Fact] // VR-07-022
    public async Task The_check_needs_1_to_100_known_medicines()
    {
        var patient = await Pharmacy.PatientAsync();
        foreach (var ids in new[] { [], new[] { Guid.NewGuid() }, [.. Enumerable.Range(0, 101).Select(_ => Guid.NewGuid())] })
        {
            (await Pharmacy.Owner.PostAsync(CheckUrl(patient), new { medicineIds = ids })).FieldError("medicineIds").Should().Be("PATIENTS.INVALID_ALLERGY_CHECK");
        }

        (await ChecksAsync(patient)).Should().Be(0, "nothing was shown");
    }

    [Fact]
    public async Task An_empty_acknowledgement_in_the_check_is_not_a_choice()
    {
        var (patient, medicine, allergy, _) = await AllergicAsync();
        var cashier = await Pharmacy.UserAsync(SystemRoles.Cashier);

        var check = await cashier.PostAsync(CheckUrl(patient), new { medicineIds = new[] { medicine }, acknowledgements = new object?[] { null } });

        check.Status.Should().Be(200, check.Text);
        check["requiredOverride"].ValueKind.Should().Be(JsonValueKind.Null, "the alert has no answer yet");
        check["matches"][0].GetProperty("allergyId").GetGuid().Should().Be(allergy);
    }

    [Fact] // US-07-07-AC10, TS-07-055 (CS-07)
    public async Task The_check_of_another_branch_is_refused_and_not_logged()
    {
        var (cashier, patient) = (await Pharmacy.UserAsync(SystemRoles.Cashier), await Pharmacy.PatientAsync());

        var refused = await cashier.PostAsync(CheckUrl(patient, Pharmacy.OtherBranchId), new { medicineIds = new[] { Guid.NewGuid() } });

        (refused.Status, refused.Code).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
        (await ChecksAsync(patient)).Should().Be(0);
    }

    [Fact] // US-07-07-AC5, AC7, AC9, TS-07-050, TS-07-052, TS-07-054
    public async Task A_sale_waits_for_the_acknowledgement_of_every_match()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (first, second) = (await Pharmacy.IngredientAsync(), await Pharmacy.IngredientAsync());
        var (patient, medicine) = (await PatientWithConsentAsync(), await MedicineWithAsync(first, second));
        var known = await AllergyAsync(patient, first);
        (await pharmacist.User.PostAsync(CheckUrl(patient), new { medicineIds = new[] { medicine } }))["matches"].GetArrayLength().Should().Be(1);

        var added = await AllergyAsync(patient, second); // after the POS had checked
        var refused = await NotSoldAsync(422, "PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED", () => SellToAsync(pharmacist, patient, 10, [Line(medicine)], [Accepted(medicine, known)]));
        refused["matches"].EnumerateArray().Select(m => m.GetProperty("allergyId").GetGuid()).Should().Equal(added);
        (await ChecksAsync(patient)).Should().Be(2, "the refusal names an allergy, so it is logged although the sale was rolled back");
        var noText = await NotSoldAsync(400, "COMMON.VALIDATION_FAILED", () => SellToAsync(pharmacist, patient, 10, [Line(medicine)], [Accepted(medicine, known), Accepted(medicine, added, "Other", " ")]));
        noText.FieldError("allergyAcknowledgements[1].reasonText").Should().Be("PATIENTS.ALLERGY_ACK_REASON_REQUIRED");

        var sold = Completed(await SellToAsync(pharmacist, patient, 10, [Line(medicine)], [Accepted(medicine, known), Accepted(medicine, added, "Other", "Took it last month")]));

        (await Pharmacy.ScalarAsync<string>("SELECT string_agg(reason_code || ':' || COALESCE(reason_text, ''), ',' ORDER BY reason_code) FROM patients.allergy_alert_acknowledgements WHERE sale_id = @s AND acknowledged_by = @u",
            ("s", sold.Id), ("u", pharmacist.User.Id))).Should().Be("Other:Took it last month,PrescriberConfirmed:");
    }

    [Fact] // US-07-07-AC6, AC12, US-06-25-AC3, TS-07-051, TS-07-056, BR-07-011
    public async Task A_pharmacist_acknowledges_for_a_cashier()
    {
        var (drawer, pharmacist) = (await Pharmacy.DrawerAsync(), await Pharmacy.UserAsync(SystemRoles.Pharmacist));
        var (patient, medicine, allergy, ingredient) = await AllergicAsync();
        object[] accepted = [Accepted(medicine, allergy)];
        var refused = await NotSoldAsync(403, "IDENTITY.PERMISSION_DENIED", () => SellToAsync(drawer, patient, 10, [Line(medicine)], accepted));
        var asked = await drawer.User.PostAsync(CheckUrl(patient), new { medicineIds = new[] { medicine }, acknowledgements = accepted });
        asked["requiredOverride"].GetRawText().Should().Be(refused["requiredOverride"].GetRawText(), "the POS can ask before it sells");

        // Somebody who may not acknowledge cannot approve it either.
        var cashier = await Pharmacy.UserAsync(SystemRoles.Cashier);
        var required = refused["requiredOverride"];
        var denied = await drawer.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/auth/override", new
        {
            overriderEmail = cashier.Email, password = TestPharmacy.Password, permission = required.Text("permission"), contextType = required.Text("contextType"), contextHash = required.Text("contextHash"),
        });
        denied.Status.Should().NotBe(200, denied.Text);

        // The approval covers these reasons for these alerts only.
        var overrideId = await drawer.User.GrantAsync(pharmacist, required);
        await NotSoldAsync(422, "SALES.OVERRIDE_INVALID", () => SellToAsync(drawer, patient, 10, [Line(medicine)], [Accepted(medicine, allergy, "PurchaseForAnotherPerson")], overrideId));
        await Pharmacy.DuringAsync("sales.payments", Faults.Error, () => NotSoldAsync(500, "COMMON.INTERNAL_ERROR", () => SellToAsync(drawer, patient, 10, [Line(medicine)], accepted, overrideId)));

        var sold = Completed(await SellToAsync(drawer, patient, 10, [Line(medicine)], accepted, overrideId));

        (await Pharmacy.ScalarAsync<long>("""
            SELECT count(*) FROM patients.allergy_alert_acknowledgements
            WHERE sale_id = @s AND sale_line_id = @l AND patient_allergy_id = @a AND active_ingredient_id = @i AND medicine_id = @m AND acknowledged_by = @u AND reason_code = 'PrescriberConfirmed'
            """, ("s", sold.Id), ("l", sold["lines"][0].GetProperty("id").GetGuid()), ("a", allergy), ("i", ingredient), ("m", medicine), ("u", pharmacist.Id))).Should().Be(1);
        await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync("DELETE FROM patients.allergy_alert_acknowledgements")).Should().ThrowAsync<Npgsql.PostgresException>("acknowledgements are append-only (NFR-07-009)");
    }

    [Fact] // US-07-07-AC8, TS-07-053
    public async Task In_block_mode_nobody_can_acknowledge()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var ((patient, medicine, allergy, _), other) = (await AllergicAsync(), await Pharmacy.InStockAsync(100));
        await Pharmacy.SetAsync(Organization, "AllergyAlertMode", "Block");
        try
        {
            await NotSoldAsync(422, "PATIENTS.ALLERGY_BLOCKED", () => SellToAsync(pharmacist, patient, 20, [Line(medicine), Line(other)]));
            await NotSoldAsync(422, "PATIENTS.ALLERGY_BLOCKED", () => SellToAsync(pharmacist, patient, 20, [Line(medicine), Line(other)], [Accepted(medicine, allergy)]));
            Completed(await SellToAsync(pharmacist, patient, 10, [Line(other)]));
        }
        finally
        {
            await Pharmacy.SetAsync(Organization, "AllergyAlertMode", "Warn");
        }
    }

    [Fact] // SPEC-07 §13 edge case 13, FR-07-018: the check fails closed
    public async Task Without_the_access_log_nothing_is_shown_and_nothing_is_sold_to_a_patient()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var ((patient, medicine, allergy, _), harmless) = (await AllergicAsync(), await Pharmacy.InStockAsync(100));
        await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            var check = await pharmacist.User.PostAsync(CheckUrl(patient), new { medicineIds = new[] { medicine } });
            (check.Status, check.Code, check.Text.Contains("ingredient", StringComparison.OrdinalIgnoreCase)).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE", false));
            await NotSoldAsync(503, "PATIENTS.ACCESS_LOG_UNAVAILABLE", () => SellToAsync(pharmacist, patient, 10, [Line(medicine)], [Accepted(medicine, allergy)]));
            await NotSoldAsync(503, "PATIENTS.ACCESS_LOG_UNAVAILABLE", () => SellToAsync(pharmacist, patient, 10, [Line(harmless)]));
            Completed(await SellToAsync(pharmacist, null, 10, [Line(harmless)]));
        }
        finally
        {
            await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }
    }

    [Fact] // US-07-07-AC5: whoever sells, a medicine that the catalog does not return was not compared with the allergies
    public async Task A_medicine_that_cannot_be_checked_is_refused()
    {
        var (patient, known, unknown) = (await Pharmacy.PatientAsync(), await Pharmacy.InStockAsync(10), Guid.NewGuid());
        var patients = Pharmacy.Factory.Services.GetRequiredService<ISalePatients>();
        var access = new SaleAccess(Pharmacy.OrganizationId, Pharmacy.BranchId, Pharmacy.OwnerId, "Owner", "POST /test", "test");

        SalePatientResult? result = null;
        await Db.TransactAsync(async s =>
        {
            result = await patients.CheckForSaleAsync(s.Transaction!, access, patient, [known, unknown], [], "Warn", s.Ct);
            return Result.Success();
        });

        (result!.Patient, result.Failure?.Code).Should().Be((null, "COMMON.VALIDATION_FAILED"));
        result.Failure!.FieldErrors!["medicineIds"].Should().Equal("PATIENTS.INVALID_ALLERGY_CHECK");
    }

    [Fact] // US-07-07-AC9 with simultaneous requests: an allergy that is being recorded is waited for
    public async Task An_allergy_recorded_during_the_sale_is_seen()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (patient, ingredient) = (await PatientWithConsentAsync(), await Pharmacy.IngredientAsync());
        var medicine = await MedicineWithAsync(ingredient);

        Task<ApiResponse>? sale = null;
        await Db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT 1 FROM patients.patients WHERE id = @p FOR NO KEY UPDATE", ("p", patient)); // as every medical change does
            sale = SellToAsync(pharmacist, patient, 10, [Line(medicine)]);
            await ((Task)sale).WaitAsync(TimeSpan.FromMilliseconds(700)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            sale.IsCompleted.Should().BeFalse("the sale waits for the change of the patient");
            await s.ExecuteAsync("""
                INSERT INTO patients.patient_allergies (id, organization_id, patient_id, active_ingredient_id, severity, source, recorded_by, recorded_by_name, recorded_at, updated_by, updated_at)
                VALUES (gen_random_uuid(), @o, @p, @i, 'Severe', 'PatientReported', @u, 'Test', now(), @u, now())
                """, ("o", Pharmacy.OrganizationId), ("p", patient), ("i", ingredient), ("u", Pharmacy.OwnerId));
            return Result.Success();
        });

        (await sale!).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");
    }

    [Fact] // US-07-07 edge cases: inactive allergies never match, withdrawn consent changes nothing (BR-07-007)
    public async Task Only_active_allergies_count_whatever_the_consent()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (patient, medicine, allergy, _) = await AllergicAsync();
        (await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/consents", new { purpose = "MedicalDataStorage", status = "Withdrawn", method = "Verbal" })).Status.Should().Be(201);
        await NotSoldAsync(422, "PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED", () => SellToAsync(pharmacist, patient, 10, [Line(medicine)]));

        await Pharmacy.ExecuteAsync("UPDATE patients.patient_allergies SET status = 'EnteredInError' WHERE id = @a", ("a", allergy));

        Completed(await SellToAsync(pharmacist, patient, 10, [Line(medicine)]));
    }

    [Fact] // TS-07-057, NFR-07-002 in small: the real figure is measured before go-live (D-16)
    public async Task A_check_of_50_medicines_is_fast()
    {
        var (patient, medicines) = (await Pharmacy.PatientAsync(), await Pharmacy.MedicinesAsync(50));
        var times = new List<double>();
        for (var i = 0; i < 21; i++)
        {
            var watch = Stopwatch.StartNew();
            (await Pharmacy.Owner.PostAsync(CheckUrl(patient), new { medicineIds = medicines })).Status.Should().Be(200);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        output.WriteLine($"Allergy check of 50 medicines: median {times[10]:F0} ms, slowest {times[^1]:F0} ms");
        times[10].Should().BeLessThan(200);
    }
}
