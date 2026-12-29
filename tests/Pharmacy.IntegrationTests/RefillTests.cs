using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Refills of prescriptions (US-08-19). They are off by default; a test turns them on.</summary>
public sealed class RefillTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    private const string Organization = "/api/v1/settings/organization";

    public override Task InitializeAsync() => AllowAsync(true);

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await Pharmacy.AssertDispensingAsync();
        await base.DisposeAsync();
    }

    private Task AllowAsync(bool allowed) => Pharmacy.SetAsync(Organization, "AllowPrescriptionRefills", allowed);

    private string RxUrl(Guid rx) => $"{Pharmacy.Prescriptions()}/{rx}";

    private async Task<ApiResponse> RefillAsync(Guid rx, TestUser? user = null) => await (user ?? Pharmacy.Owner).PostAsync($"{RxUrl(rx)}/refills", null, (await Pharmacy.PrescriptionNowAsync(rx)).ETag);

    private async Task<ApiResponse> VerifiedAsync(int refills, Guid? patient, params object[] items)
    {
        var rx = await Pharmacy.PrescriptionAsync(new { patientId = patient, items, refillsAllowed = refills });
        await Pharmacy.SetStatusAsync(rx.Id, "Verified");
        return await Pharmacy.PrescriptionNowAsync(rx.Id);
    }

    private static (string? Status, int Dispensed, int Remaining, int Used, int Fill) State(ApiResponse rx)
        => (rx["status"].GetString(), rx["items"][0].GetProperty("dispensedQuantityBaseUnits").GetInt32(), rx["items"][0].GetProperty("remainingQuantityBaseUnits").GetInt32(), rx["refillsUsed"].GetInt32(), rx["currentFillNumber"].GetInt32());

    [Fact] // US-08-19-AC1, TS-08-107
    public async Task A_refill_starts_a_new_fill_and_keeps_the_history_of_the_first()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(500);
        var rx = await VerifiedAsync(2, null, PrescriptionData.Item(medicine, 30, "BaseUnit"));
        rx["refillsAllowed"].GetInt32().Should().Be(2);
        await pharmacist.SoldAsync(30, rx.Dispense(medicine, 3));

        var refilled = await RefillAsync(rx.Id, pharmacist.User);

        refilled.Status.Should().Be(200, refilled.Text);
        State(refilled).Should().Be(("Verified", 0, 30, 1, 1));
        var last = refilled["history"].EnumerateArray().Last();
        (last.Text("fromStatus"), last.Text("toStatus"), last.Text("reason"), last.GetProperty("changedBy").GetGuid()).Should().Be(("FullyDispensed", "Verified", "Refill 1", pharmacist.User.Id));
        (await Pharmacy.AuditCountAsync("PRESCRIPTIONS.REFILL_STARTED", rx.Id)).Should().Be(1);
        refilled["dispensingRecords"].EnumerateArray().Select(r => (r.GetProperty("fillNumber").GetInt32(), r.GetProperty("quantityBaseUnits").GetInt32())).Should().Equal((0, 30));

        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        var partly = await Pharmacy.PrescriptionNowAsync(rx.Id);
        State(partly).Should().Be(("PartiallyDispensed", 10, 20, 1, 1));
        partly["dispensingRecords"].EnumerateArray().Select(r => (r.GetProperty("fillNumber").GetInt32(), r.GetProperty("quantityBaseUnits").GetInt32())).Should().Equal((0, 30), (1, 10));
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(30, [rx.Dispense(medicine, 3)]))).LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING");
    }

    [Fact] // US-08-19-AC2, TS-08-108, VR-08-037
    public async Task A_refill_is_refused_when_it_is_off_too_early_too_late_or_used_up()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(500);
        var rx = await VerifiedAsync(1, null, PrescriptionData.Item(medicine, 1));
        async Task RefusedAsync(int status, string code)
        {
            var before = await Pharmacy.PrescriptionNowAsync(rx.Id);
            var refused = await RefillAsync(rx.Id);
            (refused.Status, refused.Code).Should().Be((status, code), refused.Text);
            (await Pharmacy.PrescriptionNowAsync(rx.Id)).Text.Should().Be(before.Text);
        }

        await RefusedAsync(409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        await AllowAsync(false);
        await RefusedAsync(422, "PRESCRIPTIONS.REFILLS_DISABLED");
        await AllowAsync(true);
        await Pharmacy.AgeAsync(rx.Id, 31);
        await RefusedAsync(422, "PRESCRIPTIONS.EXPIRED");
        await Pharmacy.AgeAsync(rx.Id, 30);
        (await Pharmacy.Owner.PostAsync($"{RxUrl(rx.Id)}/refills")).Status.Should().Be(428);
        (await RefillAsync(rx.Id)).Status.Should().Be(200);
        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        await RefusedAsync(422, "PRESCRIPTIONS.NO_REFILLS_REMAINING");
    }

    [Fact] // US-08-19-AC1, AC2: two requests with one version of the prescription start one refill
    public async Task Simultaneous_requests_start_one_refill()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(500);
        var rx = await VerifiedAsync(5, null, PrescriptionData.Item(medicine, 1));
        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        var etag = (await Pharmacy.PrescriptionNowAsync(rx.Id)).ETag;

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Pharmacy.Owner.PostAsync($"{RxUrl(rx.Id)}/refills", null, etag)));

        answers.Select(a => a.Status).Should().BeEquivalentTo([200, 412, 412, 412, 412]);
        State(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be(("Verified", 0, 10, 1, 1));
    }

    [Fact] // US-08-19-AC3, TS-08-109
    public async Task Only_who_verifies_in_the_branch_starts_a_refill()
    {
        var (cashier, pharmacist) = (await Pharmacy.UserAsync(SystemRoles.Cashier), await Pharmacy.UserAsync(SystemRoles.Pharmacist));
        var rx = await VerifiedAsync(1, null, PrescriptionData.Item(await Pharmacy.InStockAsync(10)));

        (await RefillAsync(rx.Id, cashier)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacist.PostAsync($"{Pharmacy.Prescriptions(Pharmacy.OtherBranchId)}/{rx.Id}/refills", null, rx.ETag)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }

    [Fact] // FR-08-045: the number is part of the registration and only possible while refills are allowed
    public async Task The_number_of_refills_is_registered_and_edited_before_dispensing()
    {
        (await Pharmacy.Owner.RegisterAsync(new { refillsAllowed = 12 })).FieldError("refillsAllowed").Should().Be("COMMON.OUT_OF_RANGE");
        (await Pharmacy.Owner.RegisterAsync(new { refillsAllowed = -1 })).FieldError("refillsAllowed").Should().Be("COMMON.OUT_OF_RANGE");
        var rx = await Pharmacy.PrescriptionAsync(new { refillsAllowed = 11 });
        rx["refillsAllowed"].GetInt32().Should().Be(11);
        (await Pharmacy.PrescriptionAsync())["refillsAllowed"].GetInt32().Should().Be(0);

        await AllowAsync(false);
        (await Pharmacy.Owner.RegisterAsync(new { refillsAllowed = 1 })).Code.Should().Be("PRESCRIPTIONS.REFILLS_DISABLED");
        var fewer = await Pharmacy.Owner.PatchAsync(RxUrl(rx.Id), new { refillsAllowed = 2 }, rx.ETag);
        fewer["refillsAllowed"].GetInt32().Should().Be(2, fewer.Text);
        (await Pharmacy.Owner.PatchAsync(RxUrl(rx.Id), new { refillsAllowed = 3 }, fewer.ETag)).Code.Should().Be("PRESCRIPTIONS.REFILLS_DISABLED");
        (await Pharmacy.Owner.PatchAsync(RxUrl(rx.Id), new { refillsUsed = 1 }, fewer.ETag)).FieldError("refillsUsed").Should().Be("PRESCRIPTIONS.FIELD_READ_ONLY");
    }

    [Fact] // Safe choice until REG-01 and REG-02 are answered
    public async Task A_prescription_with_a_controlled_medicine_is_never_refilled()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (controlled, free) = (await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled"), await Pharmacy.InStockAsync(100));
        var rx = await VerifiedAsync(1, await Pharmacy.PatientAsync(), PrescriptionData.Item(free, 1), PrescriptionData.Item(controlled, 1));
        await pharmacist.SoldAsync(20, rx.Dispense(free), rx.Dispense(controlled, item: 1));
        (await RefillAsync(rx.Id)).Code.Should().Be("PRESCRIPTIONS.REFILL_CONTROLLED");

        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET prescription_class = 'OTC' WHERE id = @m", ("m", controlled));
        (await RefillAsync(rx.Id)).Code.Should().Be("PRESCRIPTIONS.REFILL_CONTROLLED", "it was controlled when it was dispensed");

        var later = await VerifiedAsync(1, await Pharmacy.PatientAsync(), PrescriptionData.Item(free, 1));
        await pharmacist.SoldAsync(10, later.Dispense(free));
        (await RefillAsync(later.Id)).Status.Should().Be(200);
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET prescription_class = 'Controlled' WHERE id = @m", ("m", free));
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_NOT_DISPENSABLE", () => pharmacist.SellAsync(10, [later.Dispense(free)]))).LineError(0).Should().Be("PRESCRIPTIONS.REFILL_CONTROLLED");
    }

    [Fact] // US-08-14, US-08-19: a void belongs to the fill of its sale
    public async Task A_void_changes_only_the_fill_of_its_sale()
    {
        var (pharmacist, manager) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), await Pharmacy.UserAsync(SystemRoles.Manager));
        var medicine = await Pharmacy.InStockAsync(500);
        var rx = await VerifiedAsync(2, null, PrescriptionData.Item(medicine, 3));
        var first = await pharmacist.SoldAsync(30, rx.Dispense(medicine, 3));
        (await RefillAsync(rx.Id)).Status.Should().Be(200);
        var (a, b) = (await pharmacist.SoldAsync(10, rx.Dispense(medicine)), await pharmacist.SoldAsync(20, rx.Dispense(medicine, 2)));

        // Of the present fill: back to partly dispensed, and the first fill is as it was.
        (await Pharmacy.VoidAsync(manager, b.Id)).Status.Should().Be(200);
        State(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be(("PartiallyDispensed", 10, 20, 1, 1));

        // Of the first fill: stock and money go back, but it cannot be dispensed again, neither there nor in this fill.
        (await Pharmacy.VoidAsync(manager, first.Id)).Status.Should().Be(200);
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        State(now).Should().Be(("PartiallyDispensed", 10, 20, 1, 1));
        now["dispensingRecords"].EnumerateArray().Select(r => (r.GetProperty("fillNumber").GetInt32(), r.GetProperty("quantityBaseUnits").GetInt32())).Should().Equal((0, 30), (1, 10), (1, 20), (1, -20), (0, -30));
        now["history"].EnumerateArray().Last().Text("reason").Should().Be($"Sale {b["invoiceNumber"].GetString()} voided", "the void of the first fill changes no status");
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(30, [rx.Dispense(medicine, 3)]))).LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING");

        // The only dispensing of this fill: verified again, still in this fill.
        (await Pharmacy.VoidAsync(manager, a.Id)).Status.Should().Be(200);
        State(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be(("Verified", 0, 30, 1, 1));
        await pharmacist.SoldAsync(30, rx.Dispense(medicine, 3));
        State(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be(("FullyDispensed", 30, 0, 1, 1));
    }

    [Fact] // FR-08-038: a return changes no quantity, also after a refill
    public async Task A_return_of_an_earlier_fill_changes_nothing()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(500);
        var rx = await VerifiedAsync(1, null, PrescriptionData.Item(medicine, 1));
        var sale = await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        (await RefillAsync(rx.Id)).Status.Should().Be(200);

        var returned = await pharmacist.ReturnAsync(sale.Id, [sale.Back(10)]);

        returned.Status.Should().Be(201, returned.Text);
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        State(now).Should().Be(("Verified", 0, 10, 1, 1));
        now["dispensingRecords"][0].GetProperty("returnNumbers").GetArrayLength().Should().Be(1);
    }

    [Fact] // FR-08-032: refill, void and sales of one prescription run one after the other
    public async Task Refill_void_and_sales_at_the_same_moment_never_dispense_too_much()
    {
        var drawers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Pharmacy.DrawerAsync(SystemRoles.Pharmacist)));
        var medicine = await Pharmacy.InStockAsync(1000);
        for (var round = 0; round < 3; round++)
        {
            var rx = await VerifiedAsync(1, null, PrescriptionData.Item(medicine, 2));
            var sale = await drawers[0].SoldAsync(20, rx.Dispense(medicine, 2));
            var etag = (await Pharmacy.PrescriptionNowAsync(rx.Id)).ETag;

            var refill = Pharmacy.Owner.PostAsync($"{RxUrl(rx.Id)}/refills", null, etag);
            var undo = Pharmacy.VoidAsync(Pharmacy.Owner, sale.Id);
            var sales = await Task.WhenAll(drawers.Skip(1).Select(d => d.SellAsync(10, [rx.Dispense(medicine)])));

            (await undo).Status.Should().Be(200);
            (await refill).Status.Should().BeOneOf(200, 412);
            sales.Count(s => s.Status == 201).Should().BeLessThanOrEqualTo(2, "one fill has two packs");
            sales.Where(s => s.Status != 201).Should().OnlyContain(s => s.Status == 422);
        }
    }

    [Fact] // BR-08-011, FR-08-026: after a refill was started the prescription can be cancelled, not edited
    public async Task A_refilled_prescription_stays_final()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var rx = await VerifiedAsync(1, null, PrescriptionData.Item(medicine, 1));
        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        var refilled = await RefillAsync(rx.Id);

        (await Pharmacy.Owner.PatchAsync(RxUrl(rx.Id), new { refillsAllowed = 5 }, refilled.ETag)).Code.Should().Be("PRESCRIPTIONS.IMMUTABLE_AFTER_DISPENSING");
        (await Pharmacy.Owner.PostAsync($"{RxUrl(rx.Id)}/cancel", new { reason = "Doctor changed therapy" }, refilled.ETag)).Status.Should().Be(200);
    }
}
