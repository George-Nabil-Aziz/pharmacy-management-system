using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Another medicine for a prescribed one (US-08-16). It is off by default; a test turns it on. The calculation: ItemBalanceTests.</summary>
public sealed class SubstitutionTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    private const string Organization = "/api/v1/settings/organization";
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    public override Task InitializeAsync() => AllowAsync(true);

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await Pharmacy.AssertDispensingAsync();
        await base.DisposeAsync();
    }

    private Task AllowAsync(bool allowed) => Pharmacy.SetAsync(Organization, "AllowGenericSubstitution", allowed);

    private async Task<ApiResponse> SubstituteAsync(ApiResponse rx, Guid medicine, int quantity, string reason = "OutOfStock", string? text = null, bool consent = true, int item = 0, TestUser? user = null)
        => await (user ?? Pharmacy.Owner).PostAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/items/{rx.ItemId(item)}/substitutions",
            new { substituteMedicineId = medicine, substituteQuantityBaseUnits = quantity, reason, reasonText = text, patientConsentObtained = consent }, (await Pharmacy.PrescriptionNowAsync(rx.Id)).ETag);

    private async Task SubstitutedAsync(ApiResponse rx, Guid medicine, int quantity)
    {
        var done = await SubstituteAsync(rx, medicine, quantity);
        done.Status.Should().Be(201, done.Text);
    }

    private async Task<(string? Status, int Dispensed, int Remaining)> StateAsync(ApiResponse rx)
    {
        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        return (now["status"].GetString(), now["items"][0].GetProperty("dispensedQuantityBaseUnits").GetInt32(), now["items"][0].GetProperty("remainingQuantityBaseUnits").GetInt32());
    }

    [Fact] // US-08-16-AC1, AC2, TS-08-093, TS-08-094
    public async Task An_alternative_is_approved_and_dispensed()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await Pharmacy.InStockAsync(0), await Pharmacy.InStockAsync(100));
        (await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{m}/alternatives", new { alternativeMedicineId = g })).Status.Should().Be(201);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 20, "BaseUnit"));

        var recorded = await SubstituteAsync(rx, g, 20, user: pharmacist.User);

        recorded.Status.Should().Be(201, recorded.Text);
        recorded.ETag.Should().Be((await Pharmacy.PrescriptionNowAsync(rx.Id)).ETag);
        (recorded["isActive"].GetBoolean(), recorded["isCatalogAlternative"].GetBoolean(), recorded["approvedBy"].GetGuid(), recorded["approvedByName"].GetString()).Should().Be((true, true, pharmacist.User.Id, "Test PHARMACIST"));
        recorded["approvedAt"].GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        (await Pharmacy.AuditCountAsync("PRESCRIPTIONS.SUBSTITUTED", rx.Id)).Should().Be(1);
        var context = await pharmacist.User.GetAsync(Pharmacy.ContextUrl(rx.Id));
        var substitute = context["items"][0].GetProperty("approvedSubstitutes").EnumerateArray().Should().ContainSingle().Subject;
        (substitute.GetProperty("medicineId").GetGuid(), substitute.GetProperty("availableQuantityBaseUnits").GetInt32()).Should().Be((g, 20));
        substitute.GetProperty("suggested").GetRawText().Should().Be("""{"unit":"Pack","quantity":2,"needsRounding":false}""");
        context["items"][0].IsNull("suggested").Should().BeTrue("the prescribed medicine is out of stock");

        var sold = await pharmacist.SoldAsync(20, rx.Dispense(g, 2));

        sold["lines"][0].GetProperty("prescription").GetProperty("remainingBaseUnits").GetInt32().Should().Be(0);
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 20, 0));
        var record = (await Pharmacy.PrescriptionNowAsync(rx.Id))["dispensingRecords"].EnumerateArray().Single();
        (record.GetProperty("prescribedMedicineId").GetGuid(), record.GetProperty("medicineId").GetGuid(), record.GetProperty("substitutionId").GetGuid(), record.GetProperty("quantityBaseUnits").GetInt32()).Should().Be((m, g, recorded.Id, 20));
    }

    [Fact] // US-08-16 edge case: in parts, rounded down, with voids in any order
    public async Task Parts_and_voids_of_a_substitute_never_dispense_too_much()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(rx, g, 20); // half as strong

        var first = await pharmacist.SoldAsync(5, rx.Dispense(g, 5, "BaseUnit"));
        first["lines"][0].GetProperty("prescription").GetProperty("remainingBaseUnits").GetInt32().Should().Be(8);
        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 2, 8));
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(16, [rx.Dispense(g, 16, "BaseUnit")]))).LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING");
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(8, [rx.Dispense(m, 8, "BaseUnit")]))).LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING", "the third tablet was begun");
        (await pharmacist.User.GetAsync(Pharmacy.ContextUrl(rx.Id)))["items"][0].GetProperty("availableQuantityBaseUnits").GetInt32().Should().Be(7);

        // Both medicines in one sale share the rest: 6 of 10, and 8 of 20.
        await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(10, [rx.Dispense(m, 6, "BaseUnit"), rx.Dispense(g, 4, "BaseUnit")]));
        var both = await pharmacist.SoldAsync(9, rx.Dispense(g, 3, "BaseUnit"), rx.Dispense(m, 6, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 10, 0));

        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);
        var left = await StateAsync(rx);
        left.Status.Should().Be("PartiallyDispensed");
        (await Pharmacy.VoidAsync(Pharmacy.Owner, both.Id)).Status.Should().Be(200);
        (await StateAsync(rx)).Should().Be(("Verified", 0, 10));
    }

    [Fact] // US-08-16 edge case: a new decision ends the one before; FR-08-007: so does an edit
    public async Task A_new_substitution_replaces_the_active_one()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g, h) = (await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(rx, g, 20);
        await pharmacist.SoldAsync(5, rx.Dispense(g, 5, "BaseUnit"));

        var begun = (await Pharmacy.PrescriptionNowAsync(rx.Id))["items"][0];
        (begun.GetProperty("remainingQuantityBaseUnits").GetInt32(), begun.GetProperty("availableQuantityBaseUnits").GetInt32()).Should().Be((8, 7), "the pharmacist is told what the new decision covers");

        await SubstitutedAsync(rx, h, 7);

        var now = await Pharmacy.PrescriptionNowAsync(rx.Id);
        now["items"][0].GetProperty("substitutions").EnumerateArray().Select(u => (u.GetProperty("substituteMedicineId").GetGuid(), u.GetProperty("isActive").GetBoolean(), u.GetProperty("itemQuantityBaseUnits").GetInt32()))
            .Should().Equal((g, false, 10), (h, true, 7));
        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 3, 7), "the begun tablet is counted as given now");
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_NOT_DISPENSABLE", () => pharmacist.SellAsync(1, [rx.Dispense(g, 1, "BaseUnit")]))).LineError(0).Should().Be("PRESCRIPTIONS.MEDICINE_MISMATCH");
        await pharmacist.SoldAsync(7, rx.Dispense(h, 7, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 10, 0));
        (await SubstituteAsync(rx, g, 1)).Code.Should().Be("PRESCRIPTIONS.INVALID_STATUS_TRANSITION");

        var edited = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(edited, g, 10);
        (await Pharmacy.Owner.PatchAsync($"{Pharmacy.Prescriptions()}/{edited.Id}", new { notes = "Second page" }, (await Pharmacy.PrescriptionNowAsync(edited.Id)).ETag)).Status.Should().Be(200);
        await Pharmacy.SetStatusAsync(edited.Id, "Verified");
        (await pharmacist.SellAsync(1, [edited.Dispense(g, 1, "BaseUnit")])).Code.Should().Be("SALES.PRESCRIPTION_NOT_DISPENSABLE");
    }

    [Fact] // US-08-16-AC3, AC4, AC5, AC6, TS-08-095, TS-08-096, VR-08-036
    public async Task Invalid_substitutions_are_refused()
    {
        var (m, g, cashier) = (await Pharmacy.InStockAsync(10), await Pharmacy.InStockAsync(10), await Pharmacy.UserAsync(SystemRoles.Cashier));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 20, "BaseUnit"));
        async Task RefusedAsync(Task<ApiResponse> call, int status, string code) => ((await call) is var r ? (r.Status, r.Code) : default).Should().Be((status, code));

        await RefusedAsync(SubstituteAsync(rx, g, 20, consent: false), 422, "PRESCRIPTIONS.CONSENT_REQUIRED");
        await RefusedAsync(SubstituteAsync(rx, m, 20), 422, "PRESCRIPTIONS.SUBSTITUTION_INVALID");
        await RefusedAsync(SubstituteAsync(rx, Guid.NewGuid(), 20), 422, "PRESCRIPTIONS.SUBSTITUTION_INVALID");
        var inactive = await Pharmacy.InStockAsync(0);
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", inactive));
        await RefusedAsync(SubstituteAsync(rx, inactive, 20), 422, "PRESCRIPTIONS.SUBSTITUTION_INVALID");
        await RefusedAsync(SubstituteAsync(rx, g, 20, "Other"), 422, "PRESCRIPTIONS.SUBSTITUTION_REASON_REQUIRED");
        await RefusedAsync(SubstituteAsync(rx, g, 20, "Other", "abc"), 422, "PRESCRIPTIONS.SUBSTITUTION_REASON_REQUIRED");
        (await SubstituteAsync(rx, g, 0)).FieldError("substituteQuantityBaseUnits").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");
        (await SubstituteAsync(rx, g, 10_000)).FieldError("substituteQuantityBaseUnits").Should().Be("PRESCRIPTIONS.QUANTITY_INVALID");
        (await SubstituteAsync(rx, g, 20, "Cheaper")).FieldError("reason").Should().Be("COMMON.VALUE_INVALID");
        await RefusedAsync(SubstituteAsync(rx, g, 20, user: cashier), 403, "IDENTITY.PERMISSION_DENIED");
        await AllowAsync(false);
        await RefusedAsync(SubstituteAsync(rx, g, 20), 422, "PRESCRIPTIONS.SUBSTITUTION_DISABLED");
        await AllowAsync(true);
        await Pharmacy.AgeAsync(rx.Id, 31);
        await RefusedAsync(SubstituteAsync(rx, g, 20), 422, "PRESCRIPTIONS.EXPIRED");
        await Pharmacy.SetStatusAsync(rx.Id, "PendingVerification");
        await RefusedAsync(SubstituteAsync(rx, g, 20), 409, "PRESCRIPTIONS.INVALID_STATUS_TRANSITION");
        (await Pharmacy.PrescriptionNowAsync(rx.Id))["items"][0].GetProperty("substitutions").GetArrayLength().Should().Be(0);
    }

    [Fact] // US-08-16-AC7 and AC3 with the setting off
    public async Task A_medicine_that_the_catalog_does_not_list_is_marked()
    {
        var (m, h) = (await Pharmacy.InStockAsync(10), await Pharmacy.InStockAsync(10));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 20, "BaseUnit"));
        await Pharmacy.SetAsync(Organization, "RequireConsentForSubstitution", false);
        try
        {
            var recorded = await SubstituteAsync(rx, h, 20, "PatientRequest", consent: false);

            recorded.Status.Should().Be(201, recorded.Text);
            (recorded["isCatalogAlternative"].GetBoolean(), recorded["patientConsentObtained"].GetBoolean(), recorded["reason"].GetString()).Should().Be((false, false, "PatientRequest"));
        }
        finally
        {
            await Pharmacy.SetAsync(Organization, "RequireConsentForSubstitution", true);
        }
    }

    [Fact] // US-08-16 edge case, FR-08-042, BR-08-014
    public async Task A_controlled_substitute_follows_every_rule_of_controlled_medicines()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, c) = (await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled"));
        (await SubstituteAsync(await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 1)), c, 10)).Code.Should().Be("PRESCRIPTIONS.PATIENT_REQUIRED");
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync("Mona Substitute"), PrescriptionData.Item(m, 1));
        (await SubstituteAsync(rx, c, 10)).Code.Should().Be("PRESCRIPTIONS.ATTACHMENT_REQUIRED");
        (await Pharmacy.Owner.UploadAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/attachments", Png, "rx.png", "image/png")).Status.Should().Be(201);
        await SubstitutedAsync(rx, c, 10);

        var helper = await CashDrawer.OpenAsync(await Pharmacy.CustomUserAsync("sales.pos.sell", "sales.cash-sessions.open-close", "prescriptions.dispense"));
        (await Pharmacy.RefusedAsync(403, "SALES.CONTROLLED_DISPENSE_FORBIDDEN", () => helper.SellAsync(10, [rx.Dispense(c)]))).LineError(0).Should().Be("PRESCRIPTIONS.CONTROLLED_DISPENSE_FORBIDDEN");
        var sold = await pharmacist.SoldAsync(10, rx.Dispense(c));
        (await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id)).Status.Should().Be(200);

        (await Pharmacy.ScalarAsync<string>("SELECT string_agg(concat_ws('|', entry_type, medicine_id, quantity_base_units, balance_after_base_units, patient_name), ',' ORDER BY seq) FROM prescriptions.controlled_medicine_register_entries WHERE prescription_id = @p", ("p", rx.Id)))
            .Should().Be($"Dispensing|{c}|10|90|Mona Substitute,Reversal|{c}|-10|100|Mona Substitute");
        (await StateAsync(rx)).Should().Be(("Verified", 0, 10));
    }

    [Fact] // US-08-16, US-08-19: a refill is decided anew, and a controlled substitute stops it for good
    public async Task A_refill_starts_without_the_substitution_of_the_fill_before()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        await Pharmacy.SetAsync(Organization, "AllowPrescriptionRefills", true);
        var (m, g, c) = (await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100), await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled"));
        var rx = await Pharmacy.PrescriptionAsync(new { patientId = await Pharmacy.PatientAsync(), items = new[] { PrescriptionData.Item(m, 1) }, refillsAllowed = 2 });
        (await Pharmacy.Owner.UploadAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/attachments", Png, "rx.png", "image/png")).Status.Should().Be(201);
        await Pharmacy.SetStatusAsync(rx.Id, "Verified");
        await SubstitutedAsync(rx, g, 10);
        var first = await pharmacist.SoldAsync(10, rx.Dispense(g));

        (await Pharmacy.Owner.PostAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/refills", null, (await Pharmacy.PrescriptionNowAsync(rx.Id)).ETag)).Status.Should().Be(200);

        (await StateAsync(rx)).Should().Be(("Verified", 0, 10));
        (await pharmacist.SellAsync(10, [rx.Dispense(g)])).Code.Should().Be("SALES.PRESCRIPTION_NOT_DISPENSABLE");
        (await SubstituteAsync(rx, c, 10)).Code.Should().Be("PRESCRIPTIONS.REFILL_CONTROLLED");
        await pharmacist.SoldAsync(4, rx.Dispense(m, 4, "BaseUnit"));
        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);
        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 4, 6), "the void of the first fill gives nothing to this one");
    }

    [Fact] // FR-08-033: a pack that cannot be split, in units of the substitute
    public async Task A_whole_pack_of_the_substitute_needs_a_reason()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var m = await Pharmacy.InStockAsync(100);
        var g = (await Pharmacy.MedicineAsync(new { packSize = 14, allowSplitPack = false, price = new { packPrice = 10 }, prescriptionClass = "OTC" })).Id;
        await Pharmacy.BatchAsync(g, 140);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(rx, g, 20);

        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(20, [rx.Dispense(g, 2)]))).LineError(0).Should().Be("PRESCRIPTIONS.ROUNDING_REASON_REQUIRED");
        var sold = await pharmacist.SoldAsync(20, rx.Dispense(g, 2, rounding: "PackRounding"));

        (await StateAsync(rx)).Should().Be(("FullyDispensed", 14, 0), "both packs count completely, as for the prescribed medicine");
        (await Pharmacy.PrescriptionNowAsync(rx.Id))["dispensingRecords"][0].GetProperty("roundingExcessBaseUnits").GetInt32().Should().Be(8);
        (await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id)).Status.Should().Be(200);
        (await StateAsync(rx)).Should().Be(("Verified", 0, 10));
        await pharmacist.SoldAsync(10, rx.Dispense(g)); // the substitution is still there
    }

    private async Task<Guid> WholePacksAsync(int packSize)
    {
        var medicine = (await Pharmacy.MedicineAsync(new { packSize, allowSplitPack = false, price = new { packPrice = 10 }, prescriptionClass = "OTC" })).Id;
        await Pharmacy.BatchAsync(medicine, packSize * 20);
        return medicine;
    }

    [Fact] // BR-08-009, FR-08-033: after a void a rounded pack counts completely, for a substitution too
    public async Task A_substitution_covers_only_what_the_patient_does_not_hold()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await WholePacksAsync(28), await Pharmacy.InStockAsync(100));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 30, "BaseUnit"));
        var first = await pharmacist.SoldAsync(10, rx.Dispense(m));
        await pharmacist.SoldAsync(10, rx.Dispense(m, rounding: "PackRounding"));
        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);

        (await SubstituteAsync(rx, g, 2))["itemQuantityBaseUnits"].GetInt32().Should().Be(2);
        await pharmacist.SoldAsync(2, rx.Dispense(g, 2, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 30, 0));
    }

    [Fact] // The same inside a substitution: 10 of M are 20 of G, in packs of 14
    public async Task A_rounded_pack_of_the_substitute_counts_completely_after_a_void()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await Pharmacy.InStockAsync(100), await WholePacksAsync(14));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(rx, g, 20);
        var first = await pharmacist.SoldAsync(10, rx.Dispense(g));
        await pharmacist.SoldAsync(10, rx.Dispense(g, rounding: "PackRounding"));
        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);

        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 7, 3));
        await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(4, [rx.Dispense(m, 4, "BaseUnit")]));
        await pharmacist.SoldAsync(3, rx.Dispense(m, 3, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 10, 0));
    }

    [Fact] // BR-08-009: what a pack held above the approved quantity is not forgotten when another sale is voided
    public async Task A_rounded_pack_of_the_substitute_also_covers_what_a_void_gives_back()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await Pharmacy.InStockAsync(100), await WholePacksAsync(14));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 15, "BaseUnit"));
        var first = await pharmacist.SoldAsync(5, rx.Dispense(m, 5, "BaseUnit"));
        await SubstitutedAsync(rx, g, 20);
        await pharmacist.SoldAsync(20, rx.Dispense(g, 2, rounding: "PackRounding"));

        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);

        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 14, 1));
        await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(2, [rx.Dispense(m, 2, "BaseUnit")]));
        await pharmacist.SoldAsync(1, rx.Dispense(m, 1, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 15, 0));
    }

    [Fact] // US-08-16: a void can leave a begun unit that nobody can complete; it must not keep the item open for ever
    public async Task A_begun_unit_that_a_void_leaves_counts_as_given()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await Pharmacy.InStockAsync(100), await WholePacksAsync(3));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 6, "BaseUnit"));
        var first = await pharmacist.SoldAsync(3, rx.Dispense(m, 3, "BaseUnit"));
        await SubstitutedAsync(rx, g, 2); // 2 for the other 3, and a pack has 3: 4.5
        await pharmacist.SoldAsync(10, rx.Dispense(g, rounding: "PackRounding"));

        (await Pharmacy.VoidAsync(Pharmacy.Owner, first.Id)).Status.Should().Be(200);

        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 5, 1));
        (await Pharmacy.PrescriptionNowAsync(rx.Id))["items"][0].GetProperty("substitutions")[0].GetProperty("isActive").GetBoolean().Should().BeFalse();
        await pharmacist.SoldAsync(1, rx.Dispense(m, 1, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 6, 0));
    }

    [Fact] // FR-08-033: the last pack of the substitute when the prescribed medicine took a part of the rest
    public async Task A_whole_pack_of_the_substitute_beside_the_prescribed_medicine()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (m, g) = (await Pharmacy.InStockAsync(100), await WholePacksAsync(14));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(rx, g, 20);
        await pharmacist.SoldAsync(5, rx.Dispense(m, 5, "BaseUnit"));

        await pharmacist.SoldAsync(10, rx.Dispense(g, rounding: "PackRounding"));

        var state = await StateAsync(rx);
        (state.Status, state.Remaining).Should().Be(("FullyDispensed", 0));
        (await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_QUANTITY_EXCEEDED", () => pharmacist.SellAsync(10, [rx.Dispense(g, rounding: "PackRounding")]))).LineError(0).Should().Be("PRESCRIPTIONS.QUANTITY_EXCEEDS_REMAINING");
    }

    [Fact] // BR-08-010: something was given, although it is less than one unit of the prescribed medicine
    public async Task A_part_that_rounds_down_to_nothing_is_a_dispensing()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (bottle, tablets) = (await Pharmacy.InStockAsync(100, packSize: 1), await Pharmacy.InStockAsync(100));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(bottle, 1, "BaseUnit"));
        await SubstitutedAsync(rx, tablets, 20);

        var sold = await pharmacist.SoldAsync(19, rx.Dispense(tablets, 19, "BaseUnit"));
        (await StateAsync(rx)).Should().Be(("PartiallyDispensed", 0, 1));
        (await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id)).Status.Should().Be(200);
        (await StateAsync(rx)).Status.Should().Be("Verified");
    }

    [Fact] // FR-08-032, BR-08-009: the prescribed medicine and its substitute at many counters at once
    public async Task Simultaneous_sales_of_both_medicines_share_the_rest()
    {
        var drawers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Pharmacy.DrawerAsync(SystemRoles.Pharmacist)));
        var (m, g) = (await Pharmacy.InStockAsync(1000), await Pharmacy.InStockAsync(1000));
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(rx, g, 15);

        var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => drawers[i % 8].SellAsync(1, [rx.Dispense(i % 2 == 0 ? m : g, 1, "BaseUnit")])));

        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Status == 422);
        (await StateAsync(rx)).Should().Be(("FullyDispensed", 10, 0));

        // A new decision and sales with the old one: whoever comes second sees what the first one did.
        var other = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(m, 10, "BaseUnit"));
        await SubstitutedAsync(other, g, 10);
        var etag = (await Pharmacy.PrescriptionNowAsync(other.Id)).ETag;
        var sales = drawers.Select(d => d.SellAsync(3, [other.Dispense(g, 3, "BaseUnit")])).ToList();
        var replaced = await Pharmacy.Owner.PostAsync($"{Pharmacy.Prescriptions()}/{other.Id}/items/{other.ItemId()}/substitutions", new { substituteMedicineId = g, substituteQuantityBaseUnits = 5, reason = "OutOfStock", patientConsentObtained = true }, etag);
        replaced.Status.Should().BeOneOf(201, 412);
        (await Task.WhenAll(sales)).Count(a => a.Status == 201).Should().BeLessThanOrEqualTo(3);
    }

    [Fact] // US-08-17 with US-08-16: the substitute is compared with the allergies too
    public async Task An_allergy_to_the_substitute_is_an_alert()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (patient, risky, _) = await Pharmacy.AllergicAsync();
        var m = await Pharmacy.InStockAsync(100);
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(m, 1));
        await SubstitutedAsync(rx, risky, 10);

        var alert = (await pharmacist.User.GetAsync(Pharmacy.ContextUrl(rx.Id)))["alerts"].EnumerateArray().Should().ContainSingle().Subject;
        alert.GetProperty("medicineId").GetGuid().Should().Be(risky);
        (await pharmacist.SellAsync(10, [rx.Dispense(risky)])).Code.Should().Be("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED");
        (await pharmacist.User.PostAsync($"{Pharmacy.Prescriptions()}/{rx.Id}/alert-overrides", new { alertType = "Allergy", alertKey = alert.Text("alertKey"), itemId = rx.ItemId(), reason = "She took it last month" })).Status.Should().Be(201);
        await pharmacist.SoldAsync(10, rx.Dispense(risky));
    }

    [Fact] // BR-08-016, US-07-17: the decision is final; only its text goes with the patient
    public async Task A_decision_never_changes()
    {
        var (m, g, patient) = (await Pharmacy.InStockAsync(10), await Pharmacy.InStockAsync(10), await Pharmacy.PatientAsync());
        var rx = await Pharmacy.VerifiedAsync(patient, PrescriptionData.Item(m, 1));
        (await SubstituteAsync(rx, g, 10, "Other", "The brother of Mona asked for it")).Status.Should().Be(201);
        await Pharmacy.SetStatusAsync(rx.Id, "Cancelled");
        foreach (var sql in new[] { "UPDATE prescriptions.prescription_item_substitutions SET substitute_quantity_base_units = 1", "DELETE FROM prescriptions.prescription_item_substitutions" })
        {
            await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql)).Should().ThrowAsync<Npgsql.PostgresException>();
        }

        var code = await Pharmacy.ScalarAsync<string>("SELECT patient_code FROM patients.patients WHERE id = @p", ("p", patient));
        (await Pharmacy.Owner.PostAsync($"/api/v1/patients/{patient}/anonymize", new { confirmationCode = code, reason = "The person asked for it" }, key: CashDrawer.NewKey())).Status.Should().Be(200);
        (await Pharmacy.ScalarAsync<string>("SELECT reason || '|' || reason_text FROM prescriptions.prescription_item_substitutions WHERE prescription_id = @p", ("p", rx.Id))).Should().Be("Other|");
    }
}
