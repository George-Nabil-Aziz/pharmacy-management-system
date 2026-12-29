using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>A batch picked at the POS (US-06-15).</summary>
public sealed class ExplicitBatchTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    private const string Reason = "Customer box from shelf";

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await Pharmacy.AssertDispensingAsync();
        await base.DisposeAsync();
    }

    private static object Pick(Guid medicineId, Guid batch, int units = 20, string? reason = Reason, Guid? prescriptionItemId = null)
        => new { medicineId, unit = "BaseUnit", quantity = units, explicitBatchId = batch, batchReason = reason, prescriptionItemId };

    /// <summary>A medicine at 1.00 a unit with a batch that expires first and a later one.</summary>
    private async Task<(Guid Medicine, Guid First, Guid Later)> TwoBatchesAsync(int first = 50, int later = 50, decimal? laterPrice = null, string prescriptionClass = "OTC")
    {
        var (medicine, today) = (await Pharmacy.InStockAsync(0, prescriptionClass: prescriptionClass), (await Pharmacy.StockContextAsync()).BusinessDate);
        return (medicine, await Pharmacy.BatchAsync(medicine, first, today.AddDays(60)), await Pharmacy.BatchAsync(medicine, later, today.AddDays(200), price: laterPrice));
    }

    private Task<ApiResponse> QuoteAsync(TestUser user, params object[] lines) => user.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/pos/quote", new { lines });

    [Fact] // US-06-15-AC1, TS-06-090
    public async Task The_batch_in_the_hand_of_the_customer_is_sold_with_a_reason()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, first, later) = await TwoBatchesAsync();
        var key = CashDrawer.NewKey();

        var sold = Completed(await pharmacist.SellAsync(20, [Pick(medicine, later)], key: key));

        var line = sold["lines"][0];
        line.Text("batchReason").Should().Be(Reason);
        var batch = line.GetProperty("batches").EnumerateArray().Should().ContainSingle().Subject;
        (batch.GetProperty("batchId").GetGuid(), batch.GetProperty("quantityBaseUnits").GetInt32(), batch.GetProperty("isFefoOverride").GetBoolean()).Should().Be((later, 20, true));
        ((await Pharmacy.BalanceAsync(first)).OnHand, (await Pharmacy.BalanceAsync(later)).OnHand).Should().Be((50, 30));

        (await pharmacist.SellAsync(20, [Pick(medicine, later)], key: key)).Text.Should().Be(sold.Text, "the same request is one sale");
        (await Pharmacy.BalanceAsync(later)).OnHand.Should().Be(30);
        (await Pharmacy.AuditCountAsync("INVENTORY.FEFO_OVERRIDDEN", later)).Should().Be(1);
        var audit = JsonSerializer.Deserialize<JsonElement>(await Pharmacy.ScalarAsync<string>("SELECT jsonb_build_object('b', before_json, 'a', after_json)::text FROM platform.audit_logs WHERE action = 'INVENTORY.FEFO_OVERRIDDEN' AND entity_id = @b", ("b", later)));
        (audit.GetProperty("b").GetProperty("batchId").GetGuid(), audit.GetProperty("a").GetProperty("quantity").GetInt32(), audit.GetProperty("a").Text("reason")).Should().Be((first, 20, Reason));

        // A void brings it back into the same batch.
        (await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id)).Status.Should().Be(200);
        (await Pharmacy.BalanceAsync(later)).OnHand.Should().Be(50);
    }

    [Theory] // US-06-15-AC2, TS-06-091 (CS-02)
    [InlineData("Expired")]
    [InlineData("DoNotSellWindow")]
    [InlineData("Quarantined")]
    public async Task A_batch_that_may_not_be_sold_is_refused(string reason)
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(50);
        var batch = await Pharmacy.BatchAsync(medicine, 50, reason switch { "Expired" => today, "DoNotSellWindow" => today.AddDays(5), _ => today.AddDays(300) }, quarantined: reason == "Quarantined");
        var settings = $"/api/v1/branches/{Pharmacy.BranchId}/settings";
        await Pharmacy.SetAsync(settings, "DoNotSellWindowDays", 10);
        try
        {
            var refused = await Pharmacy.RefusedAsync(422, "INVENTORY.BATCH_NOT_SELLABLE", () => pharmacist.SellAsync(20, [Line(medicine), Pick(medicine, batch, 10)]));
            (refused["reason"].GetString(), refused["batchId"].GetGuid()).Should().Be((reason, batch));
            refused["errors"].EnumerateObject().Select(e => e.Name).Should().Equal("lines[1].explicitBatchId");
            (await QuoteAsync(pharmacist.User, Pick(medicine, batch, 10))).Code.Should().Be("INVENTORY.BATCH_NOT_SELLABLE");
        }
        finally
        {
            await Pharmacy.SetAsync(settings, "DoNotSellWindowDays", 0);
        }
    }

    [Fact] // US-06-15-AC3, TS-06-092
    public async Task The_batch_must_cover_the_whole_line()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, _, later) = await TwoBatchesAsync(later: 10);

        var refused = await Pharmacy.RefusedAsync(409, "INVENTORY.INSUFFICIENT_STOCK", () => pharmacist.SellAsync(20, [Pick(medicine, later)]));

        (refused["shortages"][0].GetProperty("requested").GetInt32(), refused["shortages"][0].GetProperty("sellable").GetInt32()).Should().Be((20, 10), "the 50 units of the other batch do not count");
        await Pharmacy.RefusedAsync(409, "INVENTORY.INSUFFICIENT_STOCK", () => pharmacist.SellAsync(12, [Pick(medicine, later, 6), Pick(medicine, later, 6)]));
        (await QuoteAsync(pharmacist.User, Pick(medicine, later)))["shortages"].GetArrayLength().Should().Be(1);
    }

    [Fact] // US-06-15-AC4, TS-06-093
    public async Task Without_the_permission_only_the_first_batch_can_be_picked()
    {
        var cashier = await Pharmacy.DrawerAsync();
        var (medicine, first, later) = await TwoBatchesAsync();

        await Pharmacy.RefusedAsync(403, "INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED", () => cashier.SellAsync(20, [Pick(medicine, later)]));
        (await QuoteAsync(cashier.User, Pick(medicine, later))).Code.Should().Be("INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED");
        var sold = Completed(await cashier.SellAsync(20, [Pick(medicine, first)]));

        (sold["lines"][0].GetProperty("batches")[0].GetProperty("isFefoOverride").GetBoolean(), sold["lines"][0].Text("batchReason")).Should().Be((false, Reason));
        (await Pharmacy.AuditCountAsync("INVENTORY.FEFO_OVERRIDDEN", first)).Should().Be(0);
    }

    [Fact] // US-06-15-AC5, TS-06-094 (CS-07), VR-06-028
    public async Task A_reason_and_a_batch_of_this_branch_and_medicine_are_needed()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, _, later) = await TwoBatchesAsync();
        foreach (var reason in new[] { null, "  ", "abc", new string('x', 251) })
        {
            (await Pharmacy.RefusedAsync(400, "COMMON.VALIDATION_FAILED", () => pharmacist.SellAsync(20, [Pick(medicine, later, reason: reason)]))).FieldError("lines[0].batchReason").Should().Be("SALES.NOTE_INVALID");
        }

        var elsewhere = await Pharmacy.BatchAsync(medicine, 50, branch: Pharmacy.OtherBranchId);
        (await Pharmacy.RefusedAsync(422, "INVENTORY.BATCH_NOT_SELLABLE", () => pharmacist.SellAsync(20, [Pick(medicine, elsewhere)])))["reason"].GetString().Should().Be("WrongBranch");
        var (_, _, ofOther) = await TwoBatchesAsync();
        (await Pharmacy.RefusedAsync(422, "INVENTORY.BATCH_NOT_SELLABLE", () => pharmacist.SellAsync(20, [Pick(medicine, ofOther)])))["reason"].GetString().Should().Be("WrongMedicine");
        await Pharmacy.RefusedAsync(404, "COMMON.NOT_FOUND", () => pharmacist.SellAsync(20, [Pick(medicine, Guid.NewGuid())]));
    }

    [Fact] // US-06-15 edge case, BR-06-033
    public async Task The_line_has_the_price_of_the_picked_batch()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, _, later) = await TwoBatchesAsync(laterPrice: 25);

        (await QuoteAsync(pharmacist.User, Pick(medicine, later)))["totalAmount"].GetDecimal().Should().Be(50);
        (await pharmacist.SellAsync(20, [Pick(medicine, later)])).Code.Should().Be("SALES.PRICE_MISMATCH");
        Completed(await pharmacist.SellAsync(50, [Pick(medicine, later)]))["lines"][0].GetProperty("unitPrice").GetDecimal().Should().Be(2.5m);
    }

    [Fact] // US-06-15 with US-08-15: the register names the batch that was given
    public async Task A_picked_batch_of_a_prescription_is_recorded_and_registered()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (medicine, _, later) = await TwoBatchesAsync(prescriptionClass: "Controlled");
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync(), PrescriptionData.Item(medicine, 3));

        Completed(await pharmacist.SellAsync(20, [Pick(medicine, later, prescriptionItemId: rx.ItemId())]));

        (await Pharmacy.PrescriptionNowAsync(rx.Id))["dispensingRecords"].EnumerateArray().Select(r => r.GetProperty("batchId").GetGuid()).Should().Equal(later);
        (await Pharmacy.ScalarAsync<Guid>("SELECT batch_id FROM prescriptions.controlled_medicine_register_entries WHERE prescription_id = @p", ("p", rx.Id))).Should().Be(later);
    }

    [Fact] // CS-01: sales that pick one batch and sales that take the first to expire
    public async Task Simultaneous_sales_never_oversell_a_picked_batch()
    {
        var drawers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Pharmacy.DrawerAsync(SystemRoles.Pharmacist)));
        var (medicine, first, later) = await TwoBatchesAsync(20, 20);

        var answers = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => drawers[i % 8].SellAsync(5, [i % 2 == 0 ? Pick(medicine, later, 5) : Line(medicine, 5, "BaseUnit")])));

        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Status == 409 && a.Code == "INVENTORY.INSUFFICIENT_STOCK");
        answers.Count(a => a.Status == 201).Should().Be(8);
        ((await Pharmacy.BalanceAsync(first)).OnHand, (await Pharmacy.BalanceAsync(later)).OnHand).Should().Be((0, 0));
    }
}
