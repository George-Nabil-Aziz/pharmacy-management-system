using System.Diagnostics;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The data of the labels for dispensed medicines (US-08-18). The layout is tested in the web app.</summary>
public sealed class DispensingLabelTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private static object Dosed(Guid medicineId, int packs = 1) => new
    {
        medicineId, prescribedQuantity = packs, prescribedUnit = "Pack", dosage = "قرص واحد", frequency = "كل 8 ساعات", route = "Oral", instructions = "بعد الأكل",
    };

    private Task<ApiResponse> LabelsAsync(TestUser user, Guid sale, string? lang = "both", Guid? branch = null)
        => user.GetAsync($"/api/v1/branches/{branch ?? Pharmacy.BranchId}/sales/{sale}/dispensing-labels{(lang is null ? "" : $"?lang={lang}")}");

    [Fact] // US-08-18-AC1, TS-08-102
    public async Task A_label_for_each_dispensed_medicine()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var (a, b, free) = (await Pharmacy.InStockAsync(0), await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100));
        await Pharmacy.BatchAsync(a, 10, today.AddDays(60), price: 20); // two prices, so two sale lines of one medicine
        await Pharmacy.BatchAsync(a, 50, today.AddDays(200));
        var patient = await Pharmacy.PatientAsync("منى عادل");
        var rx = await Pharmacy.VerifiedAsync(patient, Dosed(a, 2), Dosed(b));
        var sold = await pharmacist.SoldAsync(50, rx.Dispense(a, 2), rx.Dispense(b, item: 1), Line(free));
        var logged = await Pharmacy.AccessLogCountAsync(patient);

        var sheet = await LabelsAsync(pharmacist.User, sold.Id);

        sheet.Status.Should().Be(200, sheet.Text);
        (sheet["language"].GetString(), sheet["widthMm"].GetInt32(), sheet["heightMm"].GetInt32(), sheet["labels"][0].Text("patientName"), sheet["dispensedOn"].GetString()).Should().Be(("both", 50, 30, "منى عادل", today.Iso()));
        sheet["branchNameAr"].GetString().Should().NotBeNullOrEmpty();
        sheet.Body.TryGetProperty("branchPhone", out _).Should().BeTrue();
        var labels = sheet["labels"].EnumerateArray().ToList();
        labels.Select(l => (l.GetProperty("medicineId").GetGuid(), l.GetProperty("quantityBaseUnits").GetInt32())).Should().Equal((a, 20), (b, 10));
        var first = labels[0];
        (first.Text("dosage"), first.Text("frequency"), first.Text("route"), first.Text("instructions"), first.Text("prescriptionNumber"), first.IsNull("insteadOf"))
            .Should().Be(("قرص واحد", "كل 8 ساعات", "Oral", "بعد الأكل", rx["number"].GetString(), true));
        first.Text("medicineNameEn").Should().NotBeNullOrEmpty();
        (await Pharmacy.AccessLogCountAsync(patient)).Should().Be(logged + 1);
        (await LabelsAsync(pharmacist.User, sold.Id, lang: null))["language"].GetString().Should().BeOneOf("ar", "en");
    }

    [Fact] // US-08-18-AC2, TS-08-103
    public async Task A_prescription_without_a_patient_has_labels_too()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var sold = await pharmacist.SoldAsync(10, (await Pharmacy.VerifiedAsync(null, Dosed(medicine))).Dispense(medicine));

        var sheet = await LabelsAsync(pharmacist.User, sold.Id, "en");

        (sheet.Status, sheet["labels"][0].IsNull("patientName"), sheet["labels"][0].Text("dosage")).Should().Be((200, true, "قرص واحد"));
    }

    [Fact] // US-08-18-AC2: the patient chosen at the counter is not the patient of the prescription
    public async Task The_patient_of_the_sale_is_not_printed_for_a_prescription_without_one()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, patient) = (await Pharmacy.InStockAsync(100), await Pharmacy.PatientAsync("Mona Counter"));
        var (without, with) = (await Pharmacy.VerifiedAsync(null, Dosed(medicine)), await Pharmacy.VerifiedAsync(patient, Dosed(medicine)));
        var sold = Completed(await pharmacist.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = pharmacist.Id, patientId = patient, lines = new[] { without.Dispense(medicine), with.Dispense(medicine) }, payments = new[] { Cash(20) }, expectedTotal = 20,
        }, key: CashDrawer.NewKey()));

        (await LabelsAsync(pharmacist.User, sold.Id))["labels"].EnumerateArray().Select(l => l.Text("patientName")).Should().Equal(null, "Mona Counter");
    }

    [Fact] // US-08-18-AC3, AC5 and the voided sale, TS-08-104
    public async Task Only_a_sale_that_dispensed_something_has_labels()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var plain = await pharmacist.SoldAsync(10, Line(medicine));
        var none = await LabelsAsync(pharmacist.User, plain.Id);
        (none.Status, none.Code).Should().Be((422, "PRESCRIPTIONS.NO_DISPENSING_RECORDS"));
        (await LabelsAsync(pharmacist.User, Guid.NewGuid())).Code.Should().Be("COMMON.NOT_FOUND");

        var sold = await pharmacist.SoldAsync(10, (await Pharmacy.VerifiedAsync(null, Dosed(medicine))).Dispense(medicine));
        var invalid = await LabelsAsync(pharmacist.User, sold.Id, "fr");
        (invalid.Status, invalid.FieldError("lang")).Should().Be((400, "PRESCRIPTIONS.QUERY_INVALID"));
        await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id);
        var voided = await LabelsAsync(pharmacist.User, sold.Id);
        (voided.Status, voided.Code).Should().Be((409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION"));
    }

    [Fact] // US-08-18-AC4, TS-08-105
    public async Task Labels_need_the_permission_to_read_prescriptions_in_the_branch()
    {
        var (seller, pharmacist) = (await Pharmacy.CustomUserAsync("sales.pos.sell", "sales.sales.read"), await Pharmacy.UserAsync(SystemRoles.Pharmacist));

        (await LabelsAsync(seller, Guid.NewGuid())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await LabelsAsync(pharmacist, Guid.NewGuid(), branch: Pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }

    [Fact] // BR-08-020, BR-G-29
    public async Task Without_the_access_log_there_are_no_labels()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var sold = await pharmacist.SoldAsync(10, (await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync("Mona Zzsecret"), Dosed(medicine))).Dispense(medicine));
        await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            var refused = await LabelsAsync(pharmacist.User, sold.Id);
            (refused.Status, refused.Code, refused.Text.Contains("Zzsecret", StringComparison.Ordinal)).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE", false));
        }
        finally
        {
            await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }
    }

    [Fact] // US-08-18 with US-08-16: the label names the medicine in the bag, and which one it replaces
    public async Task The_label_of_a_substitute_names_both_medicines()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        await Pharmacy.SetAsync("/api/v1/settings/organization", "AllowGenericSubstitution", true);
        var (m, g) = (await Pharmacy.InStockAsync(0), await Pharmacy.InStockAsync(100));
        var rx = await Pharmacy.VerifiedAsync(null, Dosed(m));
        (await pharmacist.User.PostAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/items/{rx.ItemId()}/substitutions",
            new { substituteMedicineId = g, substituteQuantityBaseUnits = 10, reason = "OutOfStock", patientConsentObtained = true }, rx.ETag)).Status.Should().Be(201);
        var sold = await pharmacist.SoldAsync(10, rx.Dispense(g));

        var label = (await LabelsAsync(pharmacist.User, sold.Id))["labels"][0];

        label.GetProperty("medicineId").GetGuid().Should().Be(g);
        label.GetProperty("insteadOf").Text("nameEn").Should().Be(rx["items"][0].Text("medicineNameEn"));
    }

    [Fact] // TS-08-106, NFR-08-009
    public async Task Thirty_labels_come_at_once()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(1000);
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), [.. Enumerable.Range(0, 30).Select(_ => Dosed(medicine))]);
        var sold = await pharmacist.SoldAsync(300, [.. Enumerable.Range(0, 30).Select(i => rx.Dispense(medicine, item: i))]);
        await LabelsAsync(pharmacist.User, sold.Id);

        var watch = Stopwatch.StartNew();
        (await LabelsAsync(pharmacist.User, sold.Id))["labels"].GetArrayLength().Should().Be(30);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }
}
