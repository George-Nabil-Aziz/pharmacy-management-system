using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-04: draft goods receipts; US-05-05: what the validation of a draft reports.</summary>
public sealed class ReceiptDraftTests(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    [Fact] // US-05-04-AC1, AC2, TS-05-016
    public async Task A_draft_keeps_the_batch_as_typed_and_calculates_its_lines()
    {
        var medicine = await MedicineAsync();
        var month = Today.AddYears(2);

        var created = await DraftAsync(Line(medicine, " ab123 ", $"{month.Month:D2}/{month.Year}"), Line(medicine, "ab124", paid: 5, bonus: 0, cost: 12.3333m, discount: 0));

        (created["status"].GetString(), created["number"].ValueKind, created["supplierDeliveryNoteNumber"].GetString()).Should().Be(("Draft", JsonValueKind.Null, "DN-5531"));
        created["supplier"].GetProperty("id").GetGuid().Should().Be(Supplier);
        created["totalNetAmount"].GetDecimal().Should().Be(969.00m + 61.67m);
        var line = Lines(created)[0];
        line.GetProperty("medicine").GetProperty("id").GetGuid().Should().Be(medicine);
        line.GetProperty("batchNumber").GetString().Should().Be("ab123");
        line.GetProperty("expiryDate").GetString().Should().Be(Date(new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1)));
        (line.GetProperty("packSize").GetInt32(), line.GetProperty("receivedBaseUnits").GetInt32()).Should().Be((20, 220));
        (line.GetProperty("grossAmount").GetDecimal(), line.GetProperty("discountAmount").GetDecimal(), line.GetProperty("netAmount").GetDecimal(), line.GetProperty("effectiveUnitCost").GetDecimal())
            .Should().Be((1020.00m, 51.00m, 969.00m, 4.4045m));

        var read = await ReadAsync(created.Id);
        read.Text.Should().Be(created.Text);
        read.ETag.Should().Be(created.ETag);
    }

    [Fact] // US-05-04-AC3, TS-05-018
    public async Task Saving_editing_and_deleting_a_draft_never_touches_stock()
    {
        var medicine = await MedicineAsync();
        var draft = await DraftAsync(Line(medicine), Line(medicine, "B2"), Line(medicine, "B3"));
        var url = $"{Receipts}/{draft.Id}";

        (await Keeper.PutAsync(url, Receipt(Line(medicine)))).Status.Should().Be(428);
        var edited = Ok(await Keeper.PutAsync(url, Receipt(Line(medicine, "B9", paid: 1, bonus: 0, discount: 0)), draft.ETag));
        Lines(edited).Single().GetProperty("batchNumber").GetString().Should().Be("B9");
        edited["totalNetAmount"].GetDecimal().Should().Be(102.00m);
        (await Keeper.PutAsync(url, Receipt(), draft.ETag)).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");

        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine))).Should().Be(0);
        (await Keeper.DeleteAsync(url)).Status.Should().Be(204);
        (await Keeper.DeleteAsync(url)).Status.Should().Be(404);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.RECEIPT_DRAFT_DELETED", draft.Id)).Should().Be(1);
    }

    [Fact] // US-05-04-AC4, TS-05-019, VR-05-008 … VR-05-017
    public async Task Every_invalid_field_is_reported_and_the_draft_stays()
    {
        var medicine = await MedicineAsync();
        var draft = await DraftAsync(Line(medicine));
        object[] wrong =
        [
            Line(medicine, paid: 0, bonus: 0), Line(medicine, paid: 5, cost: 0), Line(medicine, discount: 120), Line(medicine, "no spaces", "31/2028", discount: 1.005m, reason: "short"),
            new { medicineId = medicine, batchNumber = "B1", expiryDate = Date(Today.AddYears(1)), manufactureDate = Date(Today.AddDays(1)), paidPacks = 1, unitCostPerPack = 1.00001m },
        ];

        var refused = await Keeper.PutAsync($"{Receipts}/{draft.Id}",
            new { supplierDeliveryDate = Date(Today.AddDays(1)), supplierInvoiceReference = new string('x', 51), lines = wrong.Concat(Enumerable.Repeat(Line(medicine), 496)) }, draft.ETag);

        (refused.Status, refused.Code).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().BeEquivalentTo(
        [
            ("supplierId", "COMMON.REQUIRED"), ("supplierInvoiceReference", "COMMON.TOO_LONG"), ("supplierDeliveryDate", "PROCUREMENT.RECEIPT_DATE_INVALID"), ("lines", "PROCUREMENT.LINE_LIMIT_EXCEEDED"),
            ("lines[0].paidPacks", "PROCUREMENT.INVALID_QUANTITY"), ("lines[1].unitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST"), ("lines[2].discountPercent", "PROCUREMENT.INVALID_DISCOUNT"),
            ("lines[3].batchNumber", "PROCUREMENT.BATCH_NUMBER_INVALID"), ("lines[3].expiryDate", "PROCUREMENT.EXPIRY_DATE_INVALID"), ("lines[3].discountPercent", "PROCUREMENT.INVALID_DISCOUNT"),
            ("lines[3].shelfLifeOverrideReason", "PROCUREMENT.REASON_REQUIRED"), ("lines[4].manufactureDate", "PROCUREMENT.MANUFACTURE_DATE_INVALID"), ("lines[4].unitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST"),
        ]);
        (await ReadAsync(draft.Id)).Text.Should().Be(draft.Text);

        (await Keeper.PostAsync(Receipts, new { supplierId = Supplier, supplierDeliveryDate = Date(Today.AddDays(-91)) })).FieldError("supplierDeliveryDate").Should().Be("PROCUREMENT.RECEIPT_DATE_INVALID");
        (await Keeper.PostAsync(Receipts, Receipt(Line(medicine, paid: 50_001, bonus: 0)))).FieldError("lines[0].paidPacks").Should().Be("PROCUREMENT.INVALID_QUANTITY", "Inventory accepts a million units a line");
        Ok(await Keeper.PostAsync(Receipts, Receipt([.. Enumerable.Range(0, 500).Select(i => Line(medicine, $"B{i}"))])), 201);
    }

    [Fact] // US-05-04 error scenarios, US-05-02-AC2 (posting: ReceiptPostingTests; purchase orders and invoices are V1), TS-05-007, E-14
    public async Task Only_active_suppliers_and_medicines_are_received()
    {
        var (medicine, inactive, supplier) = (await MedicineAsync(), await MedicineAsync(), await SupplierAsync());
        await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{inactive}/deactivate", new { reason = "Withdrawn" });
        var draft = Ok(await Keeper.PostAsync(Receipts, Receipt(supplier, Line(medicine))), 201);
        await DeactivateSupplierAsync(supplier);

        var refused = await Keeper.PostAsync(Receipts, Receipt(supplier, Line(medicine)));
        (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.SUPPLIER_INACTIVE"));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.goods_receipts WHERE supplier_id = @s", ("s", supplier))).Should().Be(1, "only the draft from before exists");
        (await Keeper.PostAsync(Receipts, Receipt(Guid.NewGuid(), Line(medicine)))).Status.Should().Be(404);
        refused = await Keeper.PostAsync(Receipts, Receipt(Line(medicine), Line(inactive)));
        (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.MEDICINE_INACTIVE"));
        Codes(refused, "lines[1].medicineId").Should().Equal("PROCUREMENT.MEDICINE_INACTIVE");
        (await Keeper.PostAsync(Receipts, Receipt(Line(Guid.NewGuid())))).Status.Should().Be(404);

        draft = Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", Receipt(supplier, Line(medicine, "B2")), draft.ETag));
        (await Keeper.PostAsync($"{Receipts}/{draft.Id}/validate")).Code.Should().Be("PROCUREMENT.SUPPLIER_INACTIVE");
        var other = await DraftAsync(Line(medicine));
        (await Keeper.PutAsync($"{Receipts}/{other.Id}", Receipt(supplier, Line(medicine)), other.ETag)).Code.Should().Be("PROCUREMENT.SUPPLIER_INACTIVE");
    }

    [Fact] // US-05-05-AC1, AC2, AC5, TS-05-021, TS-05-025
    public async Task Validation_reports_expired_and_conflicting_lines_and_warns_about_short_ones()
    {
        var medicine = await MedicineAsync();
        // Both lines of one batch are wrong together; a draft may still be saved like this.
        var draft = await DraftAsync(Line(medicine, "OLD", Date(Today)), Line(medicine, "ab1"), Line(medicine, " AB1", Date(Today.AddYears(3))));

        var refused = await Pharmacy.Owner.PostAsync($"{Receipts}/{draft.Id}/validate");
        (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.BATCH_EXPIRED"));
        Codes(refused, "lines[0].expiryDate").Should().Equal("PROCUREMENT.BATCH_EXPIRED");
        Codes(refused, "lines[1].expiryDate").Should().Equal("PROCUREMENT.BATCH_EXPIRY_CONFLICT");
        Codes(refused, "lines[2].expiryDate").Should().Equal("PROCUREMENT.BATCH_EXPIRY_CONFLICT");

        draft = Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", Receipt(Line(medicine), Line(medicine, "S1", Date(Today.AddDays(142))), Line(medicine, "S2", Date(Today.AddDays(180)))), draft.ETag));
        var warnings = Ok(await Keeper.PostAsync($"{Receipts}/{draft.Id}/validate"))["shelfLifeWarnings"];
        warnings.GetArrayLength().Should().Be(1);
        (warnings[0].GetProperty("line").GetInt32(), warnings[0].GetProperty("remainingDays").GetInt32(), warnings[0].GetProperty("minimumDays").GetInt32(), warnings[0].GetProperty("hasReason").GetBoolean())
            .Should().Be((1, 142, 180, false));

        (await Keeper.PostAsync($"{Receipts}/{(await DraftAsync()).Id}/validate")).Code.Should().Be("PROCUREMENT.RECEIPT_NO_LINES");
    }

    [Fact] // US-05-04-AC5, TS-05-019
    public async Task Without_purchase_orders_nothing_is_received_when_the_setting_says_so()
    {
        var draft = await DraftAsync(Line(await MedicineAsync()));
        await SetAsync("/api/v1/settings/organization", "AllowReceiptWithoutPurchaseOrder", false);
        try
        {
            var refused = await Keeper.PostAsync($"{Receipts}/{draft.Id}/validate");
            (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.PURCHASE_ORDER_REQUIRED"));
        }
        finally
        {
            await SetAsync("/api/v1/settings/organization", "AllowReceiptWithoutPurchaseOrder", true);
        }
    }

    [Fact] // US-05-04 edge case, E-06, BR-03-006
    public async Task A_changed_pack_size_does_not_change_the_draft_until_it_is_saved_again()
    {
        var medicine = await Pharmacy.MedicineAsync(new { packSize = 20 });
        var draft = await DraftAsync(Line(medicine.Id));
        Ok(await Pharmacy.Owner.PutAsync($"{CatalogData.Medicines}/{medicine.Id}", medicine.UpdateRequest(new { packSize = 10 }), medicine.ETag));

        Lines(await ReadAsync(draft.Id))[0].GetProperty("receivedBaseUnits").GetInt32().Should().Be(220);
        (await Keeper.PostAsync($"{Receipts}/{draft.Id}/validate")).Code.Should().Be("INVENTORY.PACK_SIZE_CHANGED");
        draft = Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", Receipt(Line(medicine.Id)), draft.ETag));
        Lines(draft)[0].GetProperty("receivedBaseUnits").GetInt32().Should().Be(110);
        Ok(await Keeper.PostAsync($"{Receipts}/{draft.Id}/validate"));
    }

    [Fact] // US-05-04-AC6, TS-05-020 (CS-07); roles and unassigned branches of every route are covered by AuthorizationTests
    public async Task A_receipt_belongs_to_its_branch()
    {
        var draft = await DraftAsync(Line(await MedicineAsync()));

        (await Pharmacy.Owner.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts/{draft.Id}")).Status.Should().Be(404);
        (await Pharmacy.Owner.DeleteAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts/{draft.Id}")).Status.Should().Be(404);
        (await Keeper.PostAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts", Receipt())).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await (await Pharmacy.UserAsync(SystemRoles.Cashier)).PostAsync(Receipts, Receipt())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }
}
