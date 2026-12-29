using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Dispensing against prescriptions through sales (US-08-12 to US-08-14, US-06-26, US-06-27).</summary>
public sealed class DispensingTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    // What a dispensing sale writes besides the tables of every sale (SaleSafetyTests), in the order it does.
    private static readonly string[] Written =
    [
        "inventory.batch_balances", "org.document_sequences", "sales.sale_lines", "prescriptions.dispensing_records", "prescriptions.prescription_items", "prescriptions.prescriptions",
        "prescriptions.prescription_status_history", "prescriptions.controlled_medicine_register_entries", "platform.audit_logs",
    ];

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await Pharmacy.AssertDispensingAsync();
        await base.DisposeAsync();
    }

    private Task<int> OnHandAsync(Guid medicine) => Pharmacy.ScalarAsync<int>("SELECT sum(on_hand)::integer FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine));

    private static (int Dispensed, int Remaining) Left(ApiResponse prescription, int item = 0)
        => (prescription["items"][item].GetProperty("dispensedQuantityBaseUnits").GetInt32(), prescription["items"][item].GetProperty("remainingQuantityBaseUnits").GetInt32());

    [Fact] // US-08-12-AC1, US-06-26-AC1, TS-08-064, TS-06-154
    public async Task The_context_shows_what_can_be_dispensed_now()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var (rxOnly, controlled, none) = (await Pharmacy.InStockAsync(500, prescriptionClass: "PrescriptionOnly"), await Pharmacy.InStockAsync(4, prescriptionClass: "Controlled"), await Pharmacy.InStockAsync(0));
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync("Mona Context"), PrescriptionData.Item(rxOnly, 3), PrescriptionData.Item(controlled, 10, "BaseUnit"), PrescriptionData.Item(none, 1));

        var context = await pharmacist.GetAsync(Pharmacy.ContextUrl(rx.Id));

        context.Status.Should().Be(200, context.Text);
        (context["number"].GetString(), context["patientName"].GetString(), context["alerts"].GetArrayLength()).Should().Be((rx["number"].GetString(), "Mona Context", 0));
        var items = context["items"].EnumerateArray().ToList();
        items.Select(i => (i.GetProperty("prescribedQuantityBaseUnits").GetInt32(), i.GetProperty("dispensedQuantityBaseUnits").GetInt32(), i.GetProperty("remainingQuantityBaseUnits").GetInt32()))
            .Should().Equal((30, 0, 30), (10, 0, 10), (10, 0, 10));
        items.Select(i => (i.GetProperty("isPrescriptionOnly").GetBoolean(), i.GetProperty("isControlled").GetBoolean(), i.GetProperty("approvedSubstitutes").GetArrayLength())).Should().Equal((true, false, 0), (true, true, 0), (false, false, 0));
        items[0].GetProperty("suggested").GetRawText().Should().Be("""{"unit":"Pack","quantity":3,"needsRounding":false}""");
        items[1].GetProperty("suggested").GetRawText().Should().Be("""{"unit":"BaseUnit","quantity":4,"needsRounding":false}""", "there are only 4 in stock");
        items[2].IsNull("suggested").Should().BeTrue();
        items[0].GetProperty("medicine").GetProperty("packPrice").GetDecimal().Should().Be(10, "the line can go into the cart as it is");
        (await Pharmacy.AccessLogCountAsync(rx["patientId"].GetGuid())).Should().BeGreaterThan(0);
    }

    [Theory] // SAC-08-02, FR-08-028, US-08-11-AC3
    [InlineData("PendingVerification", 0, 422, "PRESCRIPTIONS.NOT_DISPENSABLE")]
    [InlineData("FullyDispensed", 0, 422, "PRESCRIPTIONS.NOT_DISPENSABLE")]
    [InlineData("Cancelled", 0, 422, "PRESCRIPTIONS.NOT_DISPENSABLE")]
    [InlineData("Expired", 0, 422, "PRESCRIPTIONS.EXPIRED")]
    [InlineData("Verified", 31, 422, "PRESCRIPTIONS.EXPIRED")]
    [InlineData("Verified", 30, 200, null)]
    public async Task The_context_exists_only_while_something_can_be_dispensed(string status, int daysOld, int answer, string? code)
    {
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(await Pharmacy.InStockAsync(10)));
        await Pharmacy.SetStatusAsync(rx.Id, status);
        await Pharmacy.AgeAsync(rx.Id, daysOld);

        var context = await Pharmacy.Owner.GetAsync(Pharmacy.ContextUrl(rx.Id));

        (context.Status, context.Code).Should().Be((answer, code));
    }

    [Fact] // US-08-12-AC2, AC3, US-06-26-AC2, US-06-27-AC1, AC2, US-08-09-AC2, TS-08-065 (CS-04), TS-06-155, TS-06-161, TS-06-162
    public async Task A_prescription_is_dispensed_in_two_visits()
    {
        var (first, second) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), await Pharmacy.DrawerAsync(SystemRoles.Pharmacist));
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(0, prescriptionClass: "PrescriptionOnly");
        var (b1, b2) = (await Pharmacy.BatchAsync(medicine, 15, today.AddDays(60)), await Pharmacy.BatchAsync(medicine, 50, today.AddDays(200)));
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine, 3));

        var one = await first.SoldAsync(10, rx.Dispense(medicine));

        var printed = await first.User.PostAsync(Pharmacy.Url($"/{one.Id}/prints"), new { }, key: CashDrawer.NewKey());
        var shown = printed["sale"].GetProperty("lines")[0].GetProperty("prescription");
        (shown.Text("prescriptionNumber"), shown.GetProperty("remainingBaseUnits").GetInt32()).Should().Be((rx["number"].GetString(), 20), "the receipt shows what is left");
        var partly = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (partly["status"].GetString(), Left(partly)).Should().Be(("PartiallyDispensed", (10, 20)));
        var change = partly["history"].EnumerateArray().Last();
        (change.Text("fromStatus"), change.Text("toStatus"), change.Text("reason"), change.GetProperty("changedBy").GetGuid()).Should().Be(("Verified", "PartiallyDispensed", $"Sale {one["invoiceNumber"].GetString()}", first.User.Id));

        var two = await second.SoldAsync(20, rx.Dispense(medicine, 2));

        two["lines"][0].GetProperty("prescription").GetProperty("remainingBaseUnits").GetInt32().Should().Be(0);
        var full = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (full["status"].GetString(), Left(full)).Should().Be(("FullyDispensed", (30, 0)));
        full["dispensingRecords"].EnumerateArray().Select(r => (r.GetProperty("batchId").GetGuid(), r.GetProperty("quantityBaseUnits").GetInt32(), r.Text("saleNumber"), r.GetProperty("pharmacistUserId").GetGuid(), r.GetProperty("fillNumber").GetInt32()))
            .Should().Equal(
                (b1, 10, one["invoiceNumber"].GetString(), first.User.Id, 0), (b1, 5, two["invoiceNumber"].GetString(), second.User.Id, 0), (b2, 15, two["invoiceNumber"].GetString(), second.User.Id, 0));
        var record = full["dispensingRecords"][0];
        (record.Text("expiryDate"), record.Text("pharmacistName"), record.Text("batchNumber")!.Length > 0).Should().Be((today.AddDays(60).Iso(), "Test PHARMACIST", true));
        (await Pharmacy.AuditCountAsync("PRESCRIPTIONS.DISPENSED", record.GetProperty("id").GetGuid())).Should().Be(1);
        await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync("UPDATE prescriptions.dispensing_records SET quantity_base_units = 1")).Should().ThrowAsync<Npgsql.PostgresException>("the records are append-only");
    }

    [Fact] // US-08-12-AC4, US-06-26-AC6, US-06-27-AC3, TS-08-066, TS-06-163
    public async Task Never_more_than_remains()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(500);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        await pharmacist.SoldAsync(15, rx.Dispense(medicine, 15, "BaseUnit"));

        foreach (var lines in new object[][] { [rx.Dispense(medicine, 16, "BaseUnit")], [rx.Dispense(medicine, 1), rx.Dispense(medicine, 6, "BaseUnit")] })
        {
            var refused = await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(16, lines));
            refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString()!)).Should().Equal(lines.Select((_, i) => ($"lines[{i}].prescriptionItemId", "PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING")));
        }

        await pharmacist.SoldAsync(15, rx.Dispense(medicine, 1), rx.Dispense(medicine, 5, "BaseUnit"));
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(1, [rx.Dispense(medicine, 1, "BaseUnit")])))
            .LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING", "nothing is left");
    }

    [Fact] // US-08-12-AC5, US-08-13-AC2, US-06-26-AC5, US-08-10-AC2, US-08-11-AC3, TS-08-067, TS-08-075, TS-06-158 (CS-13)
    public async Task Medicine_branch_status_and_validity_must_fit()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, other) = (await Pharmacy.InStockAsync(500, prescriptionClass: "PrescriptionOnly"), await Pharmacy.InStockAsync(500));
        Task<ApiResponse> Rx() => Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        async Task Refused(object line, string code)
            => (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_NOT_DISPENSABLE", () => pharmacist.SellAsync(10, [line]))).LineError(0).Should().Be(code);

        await Refused((await Rx()).Dispense(other), "PRESCRIPTIONS.MEDICINE_MISMATCH");
        await Refused(new { medicineId = medicine, unit = "Pack", quantity = 1, prescriptionItemId = Guid.NewGuid() }, "PRESCRIPTIONS.NOT_DISPENSABLE");
        foreach (var (status, code) in new[] { ("Draft", "PRESCRIPTIONS.NOT_DISPENSABLE"), ("PendingVerification", "PRESCRIPTIONS.NOT_DISPENSABLE"), ("Cancelled", "PRESCRIPTIONS.NOT_DISPENSABLE"), ("Expired", "PRESCRIPTIONS.EXPIRED") })
        {
            var rx = await Rx();
            await Pharmacy.SetStatusAsync(rx.Id, status);
            await Refused(rx.Dispense(medicine), code);
        }

        var old = await Rx();
        await Pharmacy.AgeAsync(old.Id, 31); // the expiry job has not run yet
        await Refused(old.Dispense(medicine), "PRESCRIPTIONS.EXPIRED");
        await Pharmacy.AgeAsync(old.Id, 30);
        await pharmacist.SoldAsync(10, old.Dispense(medicine));

        var elsewhere = await Rx();
        await Pharmacy.ExecuteAsync("UPDATE prescriptions.prescriptions SET branch_id = @b WHERE id = @id", ("b", Pharmacy.OtherBranchId), ("id", elsewhere.Id));
        await Refused(elsewhere.Dispense(medicine), "PRESCRIPTIONS.BRANCH_MISMATCH");
        (await Pharmacy.Owner.GetAsync(Pharmacy.ContextUrl(elsewhere.Id))).Code.Should().Be("PRESCRIPTIONS.NOT_FOUND");
    }

    [Fact] // US-08-12-AC7, TS-08-069
    public async Task A_whole_pack_for_a_smaller_rest_needs_a_reason()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = (await Pharmacy.MedicineAsync(new { packSize = 14, allowSplitPack = false, price = new { packPrice = 10 }, prescriptionClass = "OTC" })).Id;
        await Pharmacy.BatchAsync(medicine, 14 * 20);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 20, "BaseUnit"));
        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        (await pharmacist.User.GetAsync(Pharmacy.ContextUrl(rx.Id)))["items"][0].GetProperty("suggested").GetRawText().Should().Be("""{"unit":"Pack","quantity":1,"needsRounding":true}""");

        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(10, [rx.Dispense(medicine)]))).LineError(0).Should().Be("PRESCRIPTIONS.ROUNDING_REASON_REQUIRED");
        (await Pharmacy.RefusedAsync(400, "COMMON.VALIDATION_FAILED", () => pharmacist.SellAsync(10, [rx.Dispense(medicine, rounding: "Because")]))).FieldError("lines[0].roundingReason").Should().Be("COMMON.VALUE_INVALID");
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(20, [rx.Dispense(medicine, 2, rounding: "PackRounding")]))).LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING");
        var sold = await pharmacist.SoldAsync(10, rx.Dispense(medicine, rounding: "PackRounding"));

        var full = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (full["status"].GetString(), Left(full)).Should().Be(("FullyDispensed", (28, 0)));
        var last = full["dispensingRecords"][1];
        (last.GetProperty("quantityBaseUnits").GetInt32(), last.GetProperty("roundingExcessBaseUnits").GetInt32()).Should().Be((14, 8));

        (await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id)).Status.Should().Be(200);
        Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((14, 6), "the excess goes back too");
        await pharmacist.SoldAsync(10, rx.Dispense(medicine, rounding: "PackRounding"));
    }

    [Fact] // US-08-12-AC7, US-08-14-AC1, BR-08-009: the patient still holds the rounded pack, although it was excess only because of the voided sale
    public async Task After_a_void_a_rounded_pack_counts_completely()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = (await Pharmacy.MedicineAsync(new { packSize = 28, allowSplitPack = false, price = new { packPrice = 10 }, prescriptionClass = "OTC" })).Id;
        await Pharmacy.BatchAsync(medicine, 28 * 20);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 30, "BaseUnit"));
        var first = await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        await pharmacist.SoldAsync(10, rx.Dispense(medicine, rounding: "PackRounding"));
        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);
        Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((28, 2));

        (await pharmacist.User.GetAsync(Pharmacy.ContextUrl(rx.Id)))["items"][0].GetProperty("suggested").GetRawText().Should().Be("""{"unit":"Pack","quantity":1,"needsRounding":true}""");
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(10, [rx.Dispense(medicine)]))).LineError(0).Should().Be("PRESCRIPTIONS.ROUNDING_REASON_REQUIRED");
        var third = await pharmacist.SoldAsync(10, rx.Dispense(medicine, rounding: "PackRounding"));

        third["lines"][0].GetProperty("prescription").GetProperty("remainingBaseUnits").GetInt32().Should().Be(0);
        var full = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (full["status"].GetString(), Left(full), full["dispensingRecords"].EnumerateArray().Last().GetProperty("roundingExcessBaseUnits").GetInt32()).Should().Be(("FullyDispensed", (56, 0), 26));
        await pharmacist.ReturnAsync(third.Id, [third.Back(28)]);
        Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((56, 0), "a return is not undispensing");
        (await Pharmacy.VoidAsync(Pharmacy.Owner, third.Id)).Code.Should().Be("SALES.SALE_NOT_VOIDABLE");
    }

    [Fact] // US-08-12-AC8, US-06-26-AC5, TS-08-070, FR-08-034
    public async Task The_patient_of_the_prescription_is_the_patient_of_the_sale()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, p, q) = (await Pharmacy.InStockAsync(500), await Pharmacy.PatientAsync("Patient P"), await Pharmacy.PatientAsync("Patient Q"));
        var (rx, ofQ) = (await Pharmacy.VerifiedAsync(p, PrescriptionData.Item(medicine, 3)), await Pharmacy.VerifiedAsync(q, PrescriptionData.Item(medicine, 3)));

        var sold = await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        sold["patient"].GetProperty("id").GetGuid().Should().Be(p);

        var wrong = await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_NOT_DISPENSABLE", () => pharmacist.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = pharmacist.Id, lines = new[] { rx.Dispense(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10, patientId = q,
        }, key: CashDrawer.NewKey()));
        wrong.LineError(0).Should().Be("PRESCRIPTIONS.PATIENT_MISMATCH");
        var mixed = await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_NOT_DISPENSABLE", () => pharmacist.SellAsync(20, [rx.Dispense(medicine), ofQ.Dispense(medicine)]));
        mixed["errors"].EnumerateObject().Select(e => e.Name).Should().Equal(["lines[1].prescriptionItemId"], "one sale has one patient");
    }

    [Fact] // US-07-07 edge case: dispensing is checked for allergies like any sale, although nobody chose the patient
    public async Task Allergies_of_the_patient_of_the_prescription_stop_the_sale()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, patient, ingredient) = (await Pharmacy.InStockAsync(100), await Pharmacy.PatientAsync(), await Pharmacy.IngredientAsync());
        var url = $"{CatalogData.Medicines}/{medicine}";
        (await Pharmacy.Owner.PutAsync($"{url}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg" } }, (await Pharmacy.Owner.GetAsync(url)).ETag)).Status.Should().Be(200);
        (await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" })).Status.Should().Be(201);
        var allergy = await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/allergies", new { activeIngredientId = ingredient, severity = "Severe", source = "PatientReported" });
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));

        var refused = await pharmacist.SellAsync(10, [rx.Dispense(medicine)]);

        (refused.Status, refused.Code, refused["patientId"].GetGuid()).Should().Be((422, "PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED", patient));
        Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((0, 30));
        var sold = Completed(await pharmacist.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = pharmacist.Id, lines = new[] { rx.Dispense(medicine) }, payments = new[] { Cash(10) }, expectedTotal = 10,
            allergyAcknowledgements = new[] { new { medicineId = medicine, allergyId = allergy.Id, reasonCode = "PrescriberConfirmed" } },
        }, key: CashDrawer.NewKey()));
        (await Pharmacy.ScalarAsync<Guid>("SELECT prescription_item_id FROM patients.allergy_alert_acknowledgements WHERE sale_id = @s", ("s", sold.Id))).Should().Be(rx.ItemId());
    }

    [Fact] // US-08-12-AC9, US-08-13-AC5, US-06-26-AC4, AC7, US-06-27-AC5, TS-08-071, TS-08-078, TS-06-157, TS-06-160, TS-06-165: every role that may dispense also has the permission for controlled medicines
    public async Task A_cashier_cannot_dispense()
    {
        var cashier = await Pharmacy.DrawerAsync();
        var (free, controlled) = (await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled"));
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(free), PrescriptionData.Item(controlled));

        await Pharmacy.RefusedAsync(403, "IDENTITY.PERMISSION_DENIED", () => cashier.User.GetAsync(Pharmacy.ContextUrl(rx.Id)));
        await Pharmacy.RefusedAsync(403, "IDENTITY.PERMISSION_DENIED", () => cashier.SellAsync(10, [rx.Dispense(free)]));
        (await Pharmacy.RefusedAsync(403, "SALES.CONTROLLED_DISPENSE_FORBIDDEN", () => cashier.SellAsync(10, [rx.Dispense(controlled, item: 1)]))).LineError(0).Should().Be("PRESCRIPTIONS.CONTROLLED_DISPENSE_FORBIDDEN");
        var quote = await cashier.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/pos/quote", new { lines = new[] { rx.Dispense(free) } });
        quote["warnings"].EnumerateArray().Select(w => w.GetString()).Should().Equal("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // US-08-12-AC6, TS-08-068, TS-06-159: 50 sales for the last pack
    public async Task Simultaneous_sales_never_dispense_more_than_was_prescribed()
    {
        var drawers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Pharmacy.DrawerAsync(SystemRoles.Pharmacist)));
        var medicine = await Pharmacy.InStockAsync(1000);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 1));

        var answers = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => drawers[i % 10].SellAsync(10, [rx.Dispense(medicine)])));

        answers.Count(a => a.Status == 201).Should().Be(1);
        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Status == 422 && a.Code == "SALES.PRESCRIPTION_QUANTITY_EXCEEDED");
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (now["status"].GetString(), Left(now), await OnHandAsync(medicine)).Should().Be(("FullyDispensed", (10, 0), 990));
    }

    [Fact] // FR-08-032: parts of one item, with two prescriptions named in opposite order
    public async Task Simultaneous_parts_add_up_and_do_not_block_each_other()
    {
        var drawers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Pharmacy.DrawerAsync(SystemRoles.Pharmacist)));
        var (m, n) = (await Pharmacy.InStockAsync(1000), await Pharmacy.InStockAsync(1000));
        var (a, b) = (await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 7, "BaseUnit")), await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(n, 7, "BaseUnit")));
        object[] lines = [a.Dispense(m, 2, "BaseUnit"), b.Dispense(n, 2, "BaseUnit")];

        var answers = await Task.WhenAll(drawers.Select((d, i) => d.SellAsync(4, i % 2 == 0 ? lines : [.. lines.Reverse()])));

        answers.Select(r => r.Status).Order().Should().Equal(201, 201, 201, 422, 422, 422, 422, 422);
        foreach (var rx in new[] { a, b })
        {
            Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((6, 1));
        }
    }

    [Fact] // US-08-10-AC2, FR-08-026: a cancellation and a sale of the same prescription run one after the other
    public async Task A_cancelled_prescription_is_not_dispensed_by_a_sale_in_progress()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        for (var i = 0; i < 5; i++)
        {
            var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 1, "BaseUnit"));

            var sale = pharmacist.SellAsync(1, [rx.Dispense(medicine, 1, "BaseUnit")]);
            var cancelled = await Pharmacy.Owner.PostAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/cancel", new { reason = "Doctor changed therapy" }, rx.ETag);
            var sold = await sale;

            (sold.Status, cancelled.Status).Should().BeOneOf((201, 412), (422, 200));
            (await Pharmacy.PrescriptionNowAsync(rx.Id))["status"].GetString().Should().Be(sold.Status == 201 ? "FullyDispensed" : "Cancelled");
        }
    }

    [Fact] // US-08-12-AC10, US-06-26-AC2, US-08-15-AC2, TS-08-072, TS-08-087 (CS-10, CS-11)
    public async Task A_failure_anywhere_leaves_no_trace_and_a_retry_dispenses_once()
    {
        var (pharmacist, key) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), CashDrawer.NewKey());
        var medicine = await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled");
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine, 3));
        Task<ApiResponse> Sell() => pharmacist.SellAsync(10, [rx.Dispense(medicine)], key: key);

        await Pharmacy.AssertNoTraceAsync(Written, async () =>
        {
            var failed = await Sell();
            failed.Status.Should().Be(500, failed.Text);
            throw new InvalidOperationException(failed.Code);
        });

        var sold = Completed(await Sell());
        (await Sell()).Text.Should().Be(sold.Text);
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (Left(now), now["dispensingRecords"].GetArrayLength()).Should().Be(((10, 20), 1));
    }

    [Fact] // US-08-14-AC1, US-06-27-AC4, TS-08-081, TS-06-164; edge case: the only dispensing
    public async Task A_void_gives_the_quantity_back()
    {
        var (pharmacist, manager) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), await Pharmacy.UserAsync(SystemRoles.Manager));
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(0);
        await Pharmacy.BatchAsync(medicine, 15, today.AddDays(60));
        await Pharmacy.BatchAsync(medicine, 50, today.AddDays(200));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        var (s1, s2, key) = (await pharmacist.SoldAsync(10, rx.Dispense(medicine)), await pharmacist.SoldAsync(20, rx.Dispense(medicine, 2)), CashDrawer.NewKey());

        var voided = await Pharmacy.VoidAsync(manager, s2.Id, key);

        voided.Status.Should().Be(200, voided.Text);
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (now["status"].GetString(), Left(now)).Should().Be(("PartiallyDispensed", (10, 20)));
        var records = now["dispensingRecords"].EnumerateArray().ToList();
        records.Select(r => r.GetProperty("quantityBaseUnits").GetInt32()).Should().Equal(10, 5, 15, -5, -15);
        records.Skip(3).Select(r => (r.GetProperty("reversesDispensingRecordId").GetGuid(), r.GetProperty("pharmacistUserId").GetGuid())).Should().Equal((records[1].GetProperty("id").GetGuid(), manager.Id), (records[2].GetProperty("id").GetGuid(), manager.Id));
        now["history"].EnumerateArray().Last().Text("reason").Should().Be($"Sale {s2["invoiceNumber"].GetString()} voided");
        (await Pharmacy.VoidAsync(manager, s2.Id, key)).Text.Should().Be(voided.Text, "a retry reverses nothing again (CS-11)");

        (await Pharmacy.VoidAsync(manager, s1.Id)).Status.Should().Be(200);
        now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (now["status"].GetString(), Left(now), now["dispensingRecords"].GetArrayLength()).Should().Be(("Verified", (0, 30), 6));
        await pharmacist.SoldAsync(30, rx.Dispense(medicine, 3));
    }

    [Fact] // FR-08-007, BR-08-011: the dispensing records and the register keep the patient and the medicine of the prescription
    public async Task A_prescription_that_was_dispensed_stays_unchanged_after_the_void()
    {
        var (pharmacist, medicine) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), await Pharmacy.InStockAsync(50));
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine));
        var sale = await pharmacist.SoldAsync(20, rx.Dispense(medicine, 2));
        (await Pharmacy.VoidAsync(await Pharmacy.UserAsync(SystemRoles.Manager), sale.Id)).Status.Should().Be(200);
        var before = await Pharmacy.PrescriptionNowAsync(rx.Id);
        before["status"].GetString().Should().Be("Verified");
        var (url, item) = ($"{Pharmacy.Prescriptions()}/{rx.Id}", before["items"][0].GetProperty("id").GetGuid());

        ApiResponse[] edits =
        [
            await Pharmacy.Owner.PatchAsync(url, new { patientId = await Pharmacy.PatientAsync("Other Patient") }, before.ETag),
            await Pharmacy.Owner.PatchAsync($"{url}/items/{item}", new { medicineId = await Pharmacy.InStockAsync(10) }, before.ETag),
        ];

        edits.Select(e => (e.Status, e.Code)).Should().AllBeEquivalentTo((409, "PRESCRIPTIONS.IMMUTABLE_AFTER_DISPENSING"));
        (await Pharmacy.PrescriptionNowAsync(rx.Id)).Text.Should().Be(before.Text);
        await pharmacist.SoldAsync(20, rx.Dispense(medicine, 2));
    }

    [Theory] // US-08-14-AC2, TS-08-082
    [InlineData("Expired")]
    [InlineData("Cancelled")]
    public async Task A_void_does_not_revive_a_prescription(string status)
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        var sale = await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        await Pharmacy.SetStatusAsync(rx.Id, status);

        (await Pharmacy.VoidAsync(Pharmacy.Owner, sale.Id)).Status.Should().Be(200);

        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (now["status"].GetString(), Left(now), now["dispensingRecords"].GetArrayLength()).Should().Be((status, (0, 30), 2));
    }

    [Fact] // US-08-14-AC3, FR-08-038, TS-08-083: a return is not undispensing
    public async Task A_return_changes_nothing_but_is_shown()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        var sale = await pharmacist.SoldAsync(10, rx.Dispense(medicine));

        var returned = await pharmacist.ReturnAsync(sale.Id, [sale.Back(10)]);

        returned.Status.Should().Be(201, returned.Text);
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        (now["status"].GetString(), Left(now)).Should().Be(("PartiallyDispensed", (10, 20)));
        now["dispensingRecords"][0].GetProperty("returnNumbers").EnumerateArray().Select(n => n.GetString()).Should().Equal(returned["returnNumber"].GetString());
    }

    [Fact] // US-08-14-AC4, TS-08-084 (CS-10)
    public async Task A_void_that_fails_leaves_the_sale_and_the_prescription()
    {
        var (pharmacist, key) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), CashDrawer.NewKey());
        var medicine = await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled");
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine, 3));
        var sale = await pharmacist.SoldAsync(10, rx.Dispense(medicine));

        await Pharmacy.AssertNoTraceAsync([.. Written.Where(t => t != "sales.sale_lines")], async () =>
        {
            var failed = await Pharmacy.VoidAsync(Pharmacy.Owner, sale.Id, key);
            failed.Status.Should().Be(500, failed.Text);
            throw new InvalidOperationException(failed.Code);
        });

        (await Pharmacy.VoidAsync(Pharmacy.Owner, sale.Id, key)).Status.Should().Be(200);
        Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((0, 30));
    }

    [Fact] // US-08-14-AC5, TS-08-085
    public async Task A_pharmacist_needs_an_approval_to_void_a_dispensing_sale()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        var sale = await pharmacist.SoldAsync(10, rx.Dispense(medicine));

        await Pharmacy.RefusedAsync(403, "IDENTITY.PERMISSION_DENIED", () => Pharmacy.VoidAsync(pharmacist.User, sale.Id));
    }

    [Fact] // BR-06-033: one line from batches with different prices stays one dispensing
    public async Task A_line_split_by_price_belongs_to_one_item()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(0);
        await Pharmacy.BatchAsync(medicine, 10, today.AddDays(60), price: 20);
        await Pharmacy.BatchAsync(medicine, 50, today.AddDays(200));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));

        var sold = await pharmacist.SoldAsync(30, rx.Dispense(medicine, 2));

        sold["lines"].EnumerateArray().Select(l => (l.GetProperty("prescription").GetProperty("itemId").GetGuid(), l.GetProperty("prescription").GetProperty("remainingBaseUnits").GetInt32())).Should().Equal((rx.ItemId(), 10), (rx.ItemId(), 10));
        Left(await Pharmacy.PrescriptionNowAsync(rx.Id)).Should().Be((20, 10));
    }
}

internal static class DispensingData
{
    public static string ContextUrl(this TestPharmacy pharmacy, Guid prescription) => $"{pharmacy.Prescriptions()}/{prescription}/dispensing-context";

    public static Guid ItemId(this ApiResponse prescription, int item = 0) => prescription["items"][item].GetProperty("id").GetGuid();

    /// <summary>A cart line for an item of the prescription.</summary>
    public static object Dispense(this ApiResponse prescription, Guid medicineId, int quantity = 1, string unit = "Pack", int item = 0, string? rounding = null)
        => new { medicineId, unit, quantity, prescriptionItemId = prescription.ItemId(item), roundingReason = rounding };

    /// <summary>Why a line was refused because of its prescription.</summary>
    public static string? LineError(this ApiResponse refused, int line = 0) => refused["errors"].GetProperty($"lines[{line}].prescriptionItemId")[0].GetString();

    /// <summary>A prescription that was verified, without the steps before it.</summary>
    public static async Task<ApiResponse> VerifiedAsync(this TestPharmacy pharmacy, Guid? patientId, params object[] items)
    {
        var prescription = await pharmacy.PrescriptionAsync(new { patientId, items });
        await pharmacy.SetStatusAsync(prescription.Id, "Verified");
        return await pharmacy.PrescriptionNowAsync(prescription.Id);
    }

    public static Task<ApiResponse> PrescriptionNowAsync(this TestPharmacy pharmacy, Guid id) => pharmacy.Owner.GetAsync($"{pharmacy.Prescriptions()}/{id}");

    public static Task<ApiResponse> VoidAsync(this TestPharmacy pharmacy, TestUser user, Guid sale, string? key = null)
        => user.PostAsync(pharmacy.Url($"/{sale}/void"), new { reason = "Wrong customer cart scanned" }, key: key ?? CashDrawer.NewKey());

    /// <summary>What must hold for every prescription: items, dispensing records, sale lines, stock movements and the controlled register agree.</summary>
    public static async Task AssertDispensingAsync(this TestPharmacy pharmacy)
    {
        var wrong = await pharmacy.ScalarAsync<string>("""
            SELECT concat_ws('; ',
                (SELECT 'items ' || string_agg(i.id::text, ',') FROM prescriptions.prescription_items i
                    WHERE i.dispensed_quantity_base_units <> (SELECT COALESCE(sum(d.quantity_base_units), 0) FROM prescriptions.dispensing_records d WHERE d.prescription_item_id = i.id AND d.substitution_id IS NULL
                        AND d.fill_number = (SELECT p.refills_used FROM prescriptions.prescriptions p WHERE p.id = i.prescription_id))
                        + (SELECT COALESCE(sum(u.counted_quantity_base_units), 0) FROM prescriptions.prescription_item_substitutions u WHERE u.prescription_item_id = i.id
                        AND u.fill_number = (SELECT p.refills_used FROM prescriptions.prescriptions p WHERE p.id = i.prescription_id))),
                (SELECT 'substitutions ' || string_agg(u.id::text, ',') FROM prescriptions.prescription_item_substitutions u
                    WHERE u.dispensed_quantity_base_units <> (SELECT COALESCE(sum(d.quantity_base_units), 0) FROM prescriptions.dispensing_records d WHERE d.substitution_id = u.id)),
                (SELECT 'together ' || string_agg(DISTINCT i.id::text, ',') FROM prescriptions.prescription_items i CROSS JOIN generate_series(0, 11) AS f (fill)
                    WHERE (SELECT COALESCE(sum(d.quantity_base_units - d.rounding_excess_base_units), 0) FROM prescriptions.dispensing_records d WHERE d.prescription_item_id = i.id AND d.substitution_id IS NULL AND d.fill_number = f.fill)
                        + (SELECT COALESCE(sum(ceil((SELECT COALESCE(sum(d.quantity_base_units - d.rounding_excess_base_units), 0) FROM prescriptions.dispensing_records d WHERE d.substitution_id = u.id)::numeric
                                * u.item_quantity_base_units / u.substitute_quantity_base_units)), 0) FROM prescriptions.prescription_item_substitutions u
                            WHERE u.prescription_item_id = i.id AND u.fill_number = f.fill) > i.prescribed_quantity_base_units),
                (SELECT 'fills ' || string_agg(DISTINCT x.id::text, ',') FROM (SELECT i.id FROM prescriptions.prescription_items i JOIN prescriptions.dispensing_records d ON d.prescription_item_id = i.id AND d.substitution_id IS NULL
                    GROUP BY i.id, d.fill_number, i.prescribed_quantity_base_units HAVING sum(d.quantity_base_units - d.rounding_excess_base_units) NOT BETWEEN 0 AND i.prescribed_quantity_base_units) x),
                (SELECT 'exceeded ' || string_agg(i.id::text, ',') FROM prescriptions.prescription_items i WHERE i.dispensed_quantity_base_units - i.rounding_excess_base_units > i.prescribed_quantity_base_units),
                (SELECT 'sale lines ' || string_agg(l.id::text, ',') FROM sales.sale_lines l JOIN sales.sales s ON s.id = l.sale_id
                    WHERE (SELECT COALESCE(sum(d.quantity_base_units), 0) FROM prescriptions.dispensing_records d WHERE d.sale_line_id = l.id AND d.prescription_item_id = l.prescription_item_id)
                       <> CASE WHEN l.prescription_item_id IS NULL OR s.status = 'Voided' THEN 0 ELSE l.quantity_base_units END),
                (SELECT 'register ' || string_agg(d.id::text, ',') FROM prescriptions.dispensing_records d JOIN sales.sale_lines l ON l.id = d.sale_line_id
                    WHERE l.is_controlled AND NOT EXISTS (SELECT 1 FROM prescriptions.controlled_medicine_register_entries e WHERE e.dispensing_record_id = d.id AND e.quantity_base_units = d.quantity_base_units)),
                (SELECT 'register numbers ' || count(*) FROM prescriptions.controlled_medicine_register_entries HAVING count(*) <> COALESCE((SELECT sum(last_value) FROM org.document_sequences WHERE doc_type = 'CMR'), 0)))
            """);
        wrong.Should().BeEmpty();
    }
}
