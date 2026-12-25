using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The register of controlled medicines (US-08-15). Numbering after failures: DispensingTests.</summary>
public sealed class ControlledRegisterTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertDispensingAsync();
        await base.DisposeAsync();
    }

    private string RegisterUrl(DateOnly from, DateOnly to, string more = "") => $"/api/v1/branches/{Pharmacy.BranchId}/controlled-register?from={from.Iso()}&to={to.Iso()}{more}";

    private static int Number(System.Text.Json.JsonElement entry) => int.Parse(entry.Text("entryNumber")!.Split('-')[^1], System.Globalization.CultureInfo.InvariantCulture);

    [Fact] // US-08-15-AC1, AC3, US-08-13-AC6, TS-08-086, TS-08-088, TS-08-079
    public async Task Dispensing_and_void_of_a_controlled_medicine_are_registered()
    {
        var (pharmacist, manager) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), await Pharmacy.UserAsync(SystemRoles.Manager));
        var today = PrescriptionData.Today;
        var medicine = (await Pharmacy.MedicineAsync(new { packSize = 10, price = new { packPrice = 10 }, prescriptionClass = "Controlled", tradeNameAr = "دواء مراقب" })).Id;
        await Pharmacy.BatchAsync(medicine, 6, today.AddDays(60), number: "B7");
        await Pharmacy.BatchAsync(medicine, 30, today.AddDays(200), number: "B8");
        await Pharmacy.BatchAsync(medicine, 4, today.AddDays(-1)); // expired stock is still in the building
        var patient = await Pharmacy.PatientAsync("Mona Register");
        var rx = await Pharmacy.PrescriptionAsync(new { patientId = patient, items = new[] { PrescriptionData.Item(medicine, 3) }, prescriber = new { fullName = "Dr. Ahmed Samir", licenseNumber = "LIC-77" } });
        await Pharmacy.SetStatusAsync(rx.Id, "Verified");

        var sold = await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        (await Pharmacy.VoidAsync(manager, sold.Id)).Status.Should().Be(200);

        var register = await pharmacist.User.GetAsync(RegisterUrl(today, today, $"&medicineId={medicine}"));
        register.Status.Should().Be(200, register.Text);
        var entries = register["items"].EnumerateArray().ToList();
        entries.Select(e => (e.Text("entryType"), e.Text("batchNumber"), e.GetProperty("quantityBaseUnits").GetInt32(), e.GetProperty("balanceAfterBaseUnits").GetInt32())).Should().Equal(
            ("Dispensing", "B7", 6, 34), ("Dispensing", "B8", 4, 30), ("Reversal", "B7", -6, 36), ("Reversal", "B8", -4, 40));
        entries.Select(Number).Should().Equal(Enumerable.Range(Number(entries[0]), 4));
        var first = entries[0];
        first.Text("entryNumber").Should().MatchRegex($@"^CAI01-CMR-{today.Year}-\d{{6}}$");
        (first.Text("patientName"), first.GetProperty("patientId").GetGuid(), first.Text("prescriberName"), first.Text("prescriberLicense")).Should().Be(("Mona Register", patient, "Dr. Ahmed Samir", "LIC-77"));
        (first.Text("prescriptionNumber"), first.Text("saleNumber"), first.GetProperty("pharmacistUserId").GetGuid(), first.Text("medicineNameAr")).Should().Be((rx["number"].GetString(), sold["invoiceNumber"].GetString(), pharmacist.User.Id, "دواء مراقب"));
        entries.Skip(2).Select(e => (e.GetProperty("reversesEntryId").GetGuid(), e.GetProperty("pharmacistUserId").GetGuid())).Should().Equal((first.GetProperty("id").GetGuid(), manager.Id), (entries[1].GetProperty("id").GetGuid(), manager.Id));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.CONTROLLED_DISPENSED' AND after_json->>'registerEntryId' = @e", ("e", first.Text("id")!))).Should().Be(1);
    }

    [Fact] // US-08-15-AC1, AC3: the void gives back to an empty batch, which the sale from the other batch does not lock
    public async Task A_void_and_a_sale_from_different_batches_write_a_continuous_balance()
    {
        var (first, second) = (await Pharmacy.DrawerAsync(SystemRoles.Pharmacist), await Pharmacy.DrawerAsync(SystemRoles.Pharmacist));
        var today = PrescriptionData.Today;
        var medicine = await Pharmacy.InStockAsync(0, prescriptionClass: "Controlled");
        await Pharmacy.BatchAsync(medicine, 10, today.AddDays(60));
        await Pharmacy.BatchAsync(medicine, 10, today.AddDays(200));
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine, 1));
        var other = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine, 1));
        var sold = await first.SoldAsync(10, rx.Dispense(medicine)); // empties the first batch

        // Both have posted their stock and wait for the number of the register at the same time.
        Task<ApiResponse>[] both = [];
        await Db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT 1 FROM org.document_sequences WHERE doc_type = 'CMR' FOR UPDATE");
            both = [Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id), second.SellAsync(5, [other.Dispense(medicine, 5, "BaseUnit")])];
            await Task.Delay(1200);
            both.Should().OnlyContain(t => !t.IsCompleted);
            return Result.Success();
        });
        (await Task.WhenAll(both)).Select(r => r.Status).Should().Equal(200, 201);

        var entries = (await first.User.GetAsync(RegisterUrl(today, today, $"&medicineId={medicine}")))["items"].EnumerateArray()
            .Select(e => (Quantity: e.GetProperty("quantityBaseUnits").GetInt32(), Balance: e.GetProperty("balanceAfterBaseUnits").GetInt32())).ToList();
        entries.Should().HaveCount(3);
        var stock = 20;
        foreach (var (quantity, balance) in entries)
        {
            balance.Should().Be(stock -= quantity, "each entry continues the balance of the one before it");
        }

        stock.Should().Be(15);
    }

    [Fact] // US-08-15-AC4, AC5, TS-08-089, TS-08-090, BR-G-29
    public async Task The_register_is_paged_and_exported()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (today, medicine, patient) = (PrescriptionData.Today, await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled"), await Pharmacy.PatientAsync("Mona Export"));
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(medicine, 3));
        for (var i = 0; i < 3; i++) await pharmacist.SoldAsync(1, rx.Dispense(medicine, 1, "BaseUnit"));
        var logged = await Pharmacy.AccessLogCountAsync(patient);

        var page = await pharmacist.User.GetAsync(RegisterUrl(today.AddDays(-366), today, $"&medicineId={medicine}&limit=2"));
        var rest = await pharmacist.User.GetAsync(RegisterUrl(today.AddDays(-366), today, $"&medicineId={medicine}&limit=2&cursor={page["nextCursor"].GetString()}"));

        page["items"].EnumerateArray().Concat(rest["items"].EnumerateArray()).Select(Number).Should().HaveCount(3).And.BeInAscendingOrder();
        rest.Body.IsNull("nextCursor").Should().BeTrue();
        (await Pharmacy.AccessLogCountAsync(patient)).Should().Be(logged + 2, "each answer names the patient");

        var export = await pharmacist.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/controlled-register/exports", new { format = "csv", from = today.Iso(), to = today.Iso(), medicineId = medicine });
        export.Status.Should().Be(200, export.Text);
        export.Text.Trim().Split("\r\n").Should().HaveCount(4).And.Subject.Skip(1).Should().OnlyContain(line => line.Contains("Mona Export"));
        (await Pharmacy.ScalarAsync<string>("SELECT after_json->>'rowCount' FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.CONTROLLED_REGISTER_EXPORTED' AND actor_user_id = @u", ("u", pharmacist.User.Id))).Should().Be("3");

        var paper = await pharmacist.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/controlled-register/exports", new { format = "pdf", from = today.Iso(), to = today.Iso(), medicineId = medicine });
        paper["items"].GetArrayLength().Should().Be(3, "the web app prints them");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'PRESCRIPTIONS.CONTROLLED_REGISTER_EXPORTED' AND actor_user_id = @u AND after_json->>'format' = 'pdf'", ("u", pharmacist.User.Id))).Should().Be(1);

        foreach (var url in new[] { RegisterUrl(today.AddDays(-367), today), RegisterUrl(today, today.AddDays(-1)) })
        {
            var refused = await pharmacist.User.GetAsync(url);
            (refused.Status, refused.Code).Should().Be((422, "PRESCRIPTIONS.REGISTER_RANGE_TOO_LARGE"));
        }
    }

    [Fact] // US-08-15-AC4: the register is medical data and fails closed
    public async Task Without_the_access_log_the_register_shows_nothing()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled");
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync("Mona Closed"), PrescriptionData.Item(medicine, 3));
        await pharmacist.SoldAsync(10, rx.Dispense(medicine));
        await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs ADD CONSTRAINT broken CHECK (false) NOT VALID");
        try
        {
            foreach (var url in new[] { RegisterUrl(PrescriptionData.Today, PrescriptionData.Today), Pharmacy.ContextUrl(rx.Id) })
            {
                var refused = await pharmacist.User.GetAsync(url);
                (refused.Status, refused.Code, refused.Text.Contains("Mona", StringComparison.Ordinal)).Should().Be((503, "PATIENTS.ACCESS_LOG_UNAVAILABLE", false));
            }
        }
        finally
        {
            await Pharmacy.ExecuteAsync("ALTER TABLE patients.patient_access_logs DROP CONSTRAINT broken");
        }
    }

    [Fact] // US-08-15-AC6, AC7, TS-08-091, TS-08-092
    public async Task Only_readers_of_the_branch_see_it_and_nobody_changes_it()
    {
        var (cashier, pharmacist) = (await Pharmacy.UserAsync(SystemRoles.Cashier), await Pharmacy.DrawerAsync(SystemRoles.Pharmacist));
        var today = PrescriptionData.Today;
        (await cashier.GetAsync(RegisterUrl(today, today))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacist.User.GetAsync(RegisterUrl(today, today).Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await Pharmacy.Owner.DeleteAsync(RegisterUrl(today, today))).Status.Should().Be(405);

        var medicine = await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled");
        await pharmacist.SoldAsync(10, (await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine))).Dispense(medicine));
        foreach (var sql in new[] { "UPDATE prescriptions.controlled_medicine_register_entries SET patient_name = 'x'", "DELETE FROM prescriptions.controlled_medicine_register_entries", "TRUNCATE prescriptions.controlled_medicine_register_entries" })
        {
            await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql)).Should().ThrowAsync<Npgsql.PostgresException>();
        }
    }

    [Fact] // BR-08-014: the medicine became controlled after the verification
    public async Task A_controlled_medicine_needs_a_patient()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled");
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));

        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_NOT_DISPENSABLE", () => pharmacist.SellAsync(10, [rx.Dispense(medicine)]))).LineError(0).Should().Be("PRESCRIPTIONS.PATIENT_REQUIRED");
    }
}
