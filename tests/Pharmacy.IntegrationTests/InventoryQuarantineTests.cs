using System.Collections.Concurrent;
using System.Text.Json;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-17: quarantine, release and recall, and how blocked stock meets the other documents.</summary>
public sealed class InventoryQuarantineTests(TestPharmacy pharmacy) : SupplierReturnTest(pharmacy)
{
    private const string Reason = "Supplier quality notice, cloudy suspension";
    private const string Recalls = "/api/v1/inventory/recalls";

    private string BatchUrl(Guid batch) => $"{Url}/batches/{batch}";

    private Task<ApiResponse> BlockAsync(Guid batch, TestUser? user = null, string? reason = Reason, string? reference = null)
        => (user ?? Manager).PostAsync(BatchUrl(batch) + "/quarantine", new { reason, recallReference = reference });

    private Task<ApiResponse> ReleaseAsync(Guid batch, string? reason = "Laboratory result is good") => Manager.PostAsync(BatchUrl(batch) + "/release", new { reason });

    private Task<ApiResponse> RecallAsync(Guid medicine, string number, TestUser? user = null, string? key = null, string? reason = Reason)
        => (user ?? Pharmacy.Owner).PostAsync(Recalls, new { medicineId = medicine, batchNumber = number, reason, recallReference = "RC-2026-14" }, key: key ?? Key());

    private Task<string> StatusAsync(Guid batch) => Pharmacy.ScalarAsync<string>("SELECT status FROM inventory.batches WHERE id = @b", ("b", batch));

    [Fact] // US-04-17-AC1, TS-04-117 (no event is published: D-13 and ASSUMPTIONS §2, 2026-12-24)
    public async Task A_quarantined_batch_is_not_sold_and_nothing_moves()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var medicine = await MedicineAsync();
        var (first, second) = (await Pharmacy.BatchAsync(medicine, 20, Today.AddDays(90)), await Pharmacy.BatchAsync(medicine, 20, Today.AddDays(200)));
        var before = Ok(await pharmacist.GetAsync(BatchUrl(first)));

        var blocked = Ok(await BlockAsync(first, pharmacist, reference: " RC-2026-14 "));

        (blocked["status"].GetString(), blocked["onHand"].GetInt32(), blocked["sellable"].GetInt32(), blocked["ineligibleReason"].GetString()).Should().Be(("Quarantined", 20, 0, "Quarantined"));
        (blocked["quarantineReason"].GetString(), blocked["recallReference"].GetString(), blocked["quarantinedBy"].GetGuid()).Should().Be((Reason, "RC-2026-14", pharmacist.Id));
        blocked["quarantinedAt"].GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        (blocked.ETag, blocked["movements"].GetArrayLength()).Should().Be(((await pharmacist.GetAsync(BatchUrl(first))).ETag, 1), "quarantine is no movement");
        blocked.ETag.Should().NotBe(before.ETag);
        (await Pharmacy.ScalarAsync<string>("SELECT concat(before_json ->> 'status', ' ', after_json ->> 'status', ' ', after_json ->> 'recallReference', ' ', after_json ->> 'reason') FROM platform.audit_logs WHERE action = 'INVENTORY.BATCH_STATUS_CHANGED' AND entity_id = @b", ("b", first)))
            .Should().Be($"Active Quarantined RC-2026-14 {Reason}");
        var context = await Pharmacy.StockContextAsync();
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 5))).Lines[0].Batches.Single().BatchId.Should().Be(second, "the batch that expires first is blocked");
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 16))).Failure!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 1, first))).Failure!.Code.Should().Be("INVENTORY.BATCH_NOT_SELLABLE");

        (await ReleaseAsync(first)).Status.Should().Be(200);
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 5))).Lines[0].Batches.Single().BatchId.Should().Be(first);
    }

    [Theory] // US-04-17-AC2, TS-04-118, BR-04-002
    [InlineData(5, 0, "Expired")]
    [InlineData(5, 40, "Active")]
    [InlineData(0, 40, "Depleted")]
    public async Task A_release_gives_the_status_of_today(int onHand, int expiresIn, string status)
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), onHand, Today.AddDays(90));
        Ok(await BlockAsync(batch, reference: "RC-1"));
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET expiry_date = @e WHERE id = @b", ("e", Today.AddDays(expiresIn)), ("b", batch));

        var released = Ok(await ReleaseAsync(batch));

        released["status"].GetString().Should().Be(status);
        foreach (var field in new[] { "quarantinedAt", "quarantinedBy", "quarantineReason", "recallReference" })
        {
            released[field].ValueKind.Should().Be(JsonValueKind.Null);
        }

        (await Pharmacy.ScalarAsync<string>("SELECT concat(before_json ->> 'status', ' ', before_json ->> 'recallReference', ' ', after_json ->> 'status', ' ', after_json ->> 'reason') FROM platform.audit_logs WHERE entity_id = @b ORDER BY occurred_at DESC, id DESC LIMIT 1", ("b", batch)))
            .Should().Be($"Quarantined RC-1 {status} Laboratory result is good");
    }

    [Fact] // US-04-17-AC3, TS-04-119, E-07
    public async Task Quarantine_waits_for_the_running_sale_and_stops_the_next_one()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 20);
        var context = await Pharmacy.StockContextAsync();
        Task<ApiResponse>? blocking = null;

        await Db.TransactAsync(async s =>
        {
            var stock = await StockLedger.LockAsync(s, context, [batch]);
            blocking = BlockAsync(batch);
            await Task.Delay(700);
            blocking.IsCompleted.Should().BeFalse("the sale holds the batch");
            (await StockLedger.PostAsync(s, context, stock, Guid.NewGuid(), [new Posting(batch, Modules.Inventory.Domain.MovementType.Sale, 3, null)])).Should().BeNull();
            return Result.Success();
        });

        (await blocking!)["onHand"].GetInt32().Should().Be(17, "the sale was first");
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 1))).Failure!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");

        await Db.TransactAsync(async s =>
        {
            await StockLedger.LockAsync(s, context, [batch]);
            Answer(await ReleaseAsync(batch)).Should().Be((503, "COMMON.LOCK_TIMEOUT"));
            return Result.Success();
        });
    }

    [Fact] // US-04-17-AC3: many sales and one quarantine at the same time
    public async Task No_sale_takes_a_batch_after_its_quarantine()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 500);
        var context = await Pharmacy.StockContextAsync();
        var sold = new ConcurrentBag<int>();

        var sales = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 15; i++)
            {
                if ((await Pharmacy.SellAsync(context, StockData.Line(medicine, 1))).Failure is null)
                {
                    sold.Add(1);
                }
            }
        })).ToList();
        await Task.Delay(50);
        var atQuarantine = Ok(await BlockAsync(batch))["onHand"].GetInt32();
        await Task.WhenAll(sales);

        (await StockOfAsync(batch)).Should().Be((atQuarantine, 0));
        (500 - sold.Count).Should().Be(atQuarantine);
    }

    [Fact] // US-04-17-AC4, TS-04-120, FR-04-048
    public async Task A_recall_blocks_the_number_in_every_branch()
    {
        var medicine = await MedicineAsync();
        var a = await Pharmacy.BatchAsync(medicine, 10, number: "L77");
        var c = await Pharmacy.BatchAsync(medicine, 4, number: "L77", branch: Pharmacy.OtherBranchId);
        var empty = await Pharmacy.BatchAsync(medicine, 0, number: "L77", cost: 3, branch: Pharmacy.OtherBranchId);
        var before = await Pharmacy.BatchAsync(medicine, 2, number: "L77", cost: 9);
        Ok(await BlockAsync(before, reason: "Broken seal on the carton"));
        var (otherNumber, otherMedicine) = (await Pharmacy.BatchAsync(medicine, 5, number: "L78"), await Pharmacy.BatchAsync(await MedicineAsync(), 5, number: "L77"));
        var key = Key();

        await Pharmacy.DuringAsync("platform.audit_logs", Faults.Error, async () => (await RecallAsync(medicine, " l77 ", key: key)).Code.Should().Be("AUDIT.WRITE_FAILED"));
        (await StatusAsync(a)).Should().Be("Active", "all or nothing");

        var recall = Ok(await RecallAsync(medicine, " l77 ", key: key));

        recall["batchNumber"].GetString().Should().Be("L77");
        recall["batches"].EnumerateArray().Select(b => (b.GetProperty("batchId").GetGuid(), b.GetProperty("branchId").GetGuid(), b.GetProperty("onHand").GetInt32(), b.GetProperty("wasQuarantined").GetBoolean()))
            .Should().BeEquivalentTo([(a, Pharmacy.BranchId, 10, false), (c, Pharmacy.OtherBranchId, 4, false), (empty, Pharmacy.OtherBranchId, 0, false), (before, Pharmacy.BranchId, 2, true)]);
        recall["batches"].EnumerateArray().Should().OnlyContain(b => b.GetProperty("branchName").GetString()!.Length > 0);
        foreach (var batch in new[] { a, c, empty, before })
        {
            (await StatusAsync(batch)).Should().Be("Quarantined");
            (await Pharmacy.AuditCountAsync("INVENTORY.BATCH_STATUS_CHANGED", batch)).Should().Be(1);
        }

        ((await StatusAsync(otherNumber)), (await StatusAsync(otherMedicine))).Should().Be(("Active", "Active"));
        (await Pharmacy.Owner.GetAsync(BatchUrl(before)))["quarantineReason"].GetString().Should().Be("Broken seal on the carton", "the first reason stays");
        (await RecallAsync(medicine, " l77 ", key: key)).Text.Should().Be(recall.Text);
        Answer(await Pharmacy.Owner.PostAsync(Recalls, new { medicineId = medicine, batchNumber = "L77", reason = Reason })).Should().Be((400, "COMMON.IDEMPOTENCY_KEY_REQUIRED"));
        Answer(await RecallAsync(medicine, "L99")).Should().Be((404, "COMMON.NOT_FOUND"));
        var invalid = await Pharmacy.Owner.PostAsync(Recalls, new { batchNumber = "a b", reason = "short", recallReference = new string('x', 101) }, key: Key());
        (invalid.FieldError("medicineId"), invalid.FieldError("batchNumber"), invalid.FieldError("reason"), invalid.FieldError("recallReference"))
            .Should().Be(("COMMON.REQUIRED", "INVENTORY.BATCH_NUMBER_INVALID", "INVENTORY.REASON_REQUIRED", "COMMON.MAX_LENGTH"));
    }

    [Fact] // US-04-17-AC5, TS-04-121
    public async Task A_recall_needs_all_branches()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 10, number: "L77");

        Answer(await RecallAsync(medicine, "L77", Manager)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await StatusAsync(batch)).Should().Be("Active");
        Ok(await RecallAsync(medicine, "L77", await Pharmacy.UserAsync(SystemRoles.Manager, allBranches: true)));
    }

    [Fact] // US-04-17-AC6, TS-04-122; US-04-17-AC7: roles and branches are in AuthorizationTests, another organization in OtherOrganizationTests (TS-04-123)
    public async Task Wrong_steps_and_short_reasons_are_refused()
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 5);

        Answer(await ReleaseAsync(batch)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
        (await BlockAsync(batch, reason: "too short")).FieldError("reason").Should().Be("INVENTORY.REASON_REQUIRED");
        (await BlockAsync(batch, reference: new string('x', 101))).FieldError("recallReference").Should().Be("COMMON.MAX_LENGTH");
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => BlockAsync(batch)));
        answers.Select(Answer).Order().Should().Equal((200, null), (409, "INVENTORY.INVALID_STATE_TRANSITION"), (409, "INVENTORY.INVALID_STATE_TRANSITION"), (409, "INVENTORY.INVALID_STATE_TRANSITION"), (409, "INVENTORY.INVALID_STATE_TRANSITION"));
        (await ReleaseAsync(batch, "short")).FieldError("reason").Should().Be("INVENTORY.REASON_REQUIRED");
        (await Pharmacy.AuditCountAsync("INVENTORY.BATCH_STATUS_CHANGED", batch)).Should().Be(1);
        Answer(await BlockAsync(await Pharmacy.BatchAsync(await MedicineAsync(), 5, branch: Pharmacy.OtherBranchId))).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await BlockAsync(batch, Keeper)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await Manager.PostAsync(BatchUrl(batch).Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal) + "/release", new { reason = Reason })).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
    }

    [Fact] // US-05-06-AC3, TS-05-027, BR-05-009: the printed number counts, also at another cost
    public async Task A_blocked_number_is_not_received()
    {
        var medicine = await MedicineAsync();
        var received = Ok(await Keeper.PostAsync($"{Receipts}/{(await DraftAsync(Line(medicine, "Q1"))).Id}/post", key: Key()));
        Ok(await BlockAsync(received["lines"][0].GetProperty("batchId").GetGuid()));

        foreach (var cost in new[] { 102m, 97m })
        {
            var draft = await DraftAsync(Line(medicine, "OK1"), Line(medicine, " q1", cost: cost));
            var refused = await Keeper.PostAsync($"{Receipts}/{draft.Id}/post", key: Key());
            Answer(refused).Should().Be((422, "PROCUREMENT.BATCH_QUARANTINED"));
            Codes(refused, "lines[1].batchNumber").Should().Equal("PROCUREMENT.BATCH_QUARANTINED");
            Codes(refused, "lines[0].batchNumber").Should().BeEmpty();
            (await ReadAsync(draft.Id))["status"].GetString().Should().Be("Draft");
            (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(0);
        }

        Ok(await ReleaseAsync(received["lines"][0].GetProperty("batchId").GetGuid()));
        Ok(await Keeper.PostAsync($"{Receipts}/{(await DraftAsync(Line(medicine, "Q1", cost: 97))).Id}/post", key: Key()));
    }

    [Fact] // US-05-06-AC3, US-04-17-AC4: whichever commits first, no sellable stock with the number is left
    public async Task A_receipt_and_a_recall_at_the_same_time_leave_nothing_sellable()
    {
        for (var i = 0; i < 6; i++)
        {
            var medicine = await MedicineAsync();
            await Pharmacy.BatchAsync(medicine, 5, Today.AddYears(2), number: "L77");
            var draft = await DraftAsync(Line(medicine, "L77"));

            var receipt = Keeper.PostAsync($"{Receipts}/{draft.Id}/post", key: Key());
            var recall = RecallAsync(medicine, "L77");

            Ok(await recall);
            Answer(await receipt).Should().BeOneOf((200, null), (422, "PROCUREMENT.BATCH_QUARANTINED"));
            (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m AND quarantined_at IS NULL", ("m", medicine))).Should().Be(0);
        }
    }

    [Fact] // BR-04-027: what a draft return to the supplier holds stays held, and the return is posted from quarantine
    public async Task Reserved_stock_can_be_blocked_and_still_goes_back_to_the_supplier()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 10);
        var draft = await HoldAsync(Back(medicine, 6));

        var blocked = Ok(await BlockAsync(batch));

        (blocked["reserved"].GetInt32(), blocked["sellable"].GetInt32()).Should().Be((6, 0));
        Ok(await PostReturnAsync(draft.Id));
        (await StockOfAsync(batch)).Should().Be((4, 0));
        var second = await HoldAsync(Back(medicine, 4));
        Ok(await ReleaseAsync(batch));
        (await StockOfAsync(batch)).Should().Be((4, 4), "a release gives nothing free that a draft holds");
        Ok(await PostReturnAsync(second.Id));
        (await StatusAsync(batch)).Should().Be("Depleted");
    }

    [Fact] // BR-04-027, BR-04-032, US-06-20 (void), US-06-24-AC3 (restock), US-08-12 (dispensing)
    public async Task Sold_goods_of_a_blocked_batch_come_back_only_with_a_void()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(0, prescriptionClass: "PrescriptionOnly");
        var batch = await Pharmacy.BatchAsync(medicine, 50);
        var rx = await Pharmacy.VerifiedAsync(null, PrescriptionData.Item(medicine, 3));
        var (voided, returned) = (await pharmacist.SoldAsync(10, rx.Dispense(medicine)), await pharmacist.SoldAsync(10, rx.Dispense(medicine)));
        Ok(await BlockAsync(batch));

        await Pharmacy.RefusedAsync(409, "INVENTORY.INSUFFICIENT_STOCK", () => pharmacist.SellAsync(10, [rx.Dispense(medicine)]));
        Ok(await Manager.VoidAsync(voided.Id));
        ((await StockOfAsync(batch)).OnHand, await StatusAsync(batch)).Should().Be((40, "Quarantined"), "it is back, and still blocked");
        var back = Completed(await pharmacist.ReturnAsync(returned.Id, [returned.Back(10)]));
        await Pharmacy.RefusedAsync(422, "SALES.RESTOCK_NOT_ALLOWED", () => Manager.InspectAsync(back, "Restocked"));
        (await StockOfAsync(batch)).OnHand.Should().Be(40);
    }

    [Fact] // BR-04-027: corrections cannot be used instead of a release
    public async Task Corrections_do_not_make_blocked_stock_sellable()
    {
        var medicine = await MedicineAsync();
        var blocked = await Pharmacy.BatchAsync(medicine, 10, Today.AddDays(300), 1, "Q1");
        var free = await Pharmacy.BatchAsync(medicine, 10, Today.AddDays(200), 1, "F1");
        Ok(await BlockAsync(blocked));
        async Task<ApiResponse> SubmitAsync(string kind, object body)
        {
            var draft = Ok(await Keeper.PostAsync($"{Url}/{kind}", body), 201);
            return await Keeper.PostAsync($"{Url}/{kind}/{draft.Id}/submit", key: Key());
        }

        object Out(Guid batch, int quantity) => new { batchId = batch, direction = "Decrease", quantity, reasonCode = "TheftOrLoss" };
        object In(Guid batch, int quantity) => new { batchId = batch, direction = "Increase", quantity, reasonCode = "CountCorrection" };
        object Relabel(Guid batch, string number) => new { batchId = batch, direction = "Reclassify", quantity = 2, reasonCode = "Reclassification", newBatch = new { batchNumber = number } };
        Task<ApiResponse> AdjustAsync(params object[] lines) => SubmitAsync("adjustments", new { lines });

        Answer(await AdjustAsync(Relabel(blocked, "NEW1"))).Should().Be((422, "INVENTORY.BATCH_QUARANTINED"));
        Answer(await AdjustAsync(Relabel(free, "Q1"))).Should().Be((422, "INVENTORY.BATCH_QUARANTINED"), "a new batch with a blocked number");
        (await AdjustAsync(Out(blocked, 1), In(free, 1)))["status"].GetString().Should().Be("PendingApproval", "stock that leaves the quarantine needs a second person");
        (await AdjustAsync(Out(free, 1), In(blocked, 1)))["status"].GetString().Should().Be("Posted");
        (await SubmitAsync("write-offs", new { type = "Damaged", lines = new[] { new { batchId = blocked, quantity = 3, note = "Broken during delivery" } } }))["status"].GetString().Should().Be("Posted");
        (await StatusAsync(blocked)).Should().Be("Quarantined");

        var found = new { direction = "Increase", quantity = 1, reasonCode = "FoundStock", newBatch = new { medicineId = medicine, batchNumber = "Q1", expiry = Date(Today.AddDays(300)), unitCost = 2 } };
        Answer(await AdjustAsync(found)).Should().Be((422, "INVENTORY.BATCH_QUARANTINED"));
        var opening = Ok(await Pharmacy.Owner.PostAsync($"{Url}/opening-balances", new { lines = new[] { new { medicineId = medicine, batchNumber = "Q1", expiry = Date(Today.AddDays(300)), unitCost = 7, units = 10 } } }), 201);
        Answer(await Pharmacy.Owner.PostAsync($"{Url}/opening-balances/{opening.Id}/post", key: Key())).Should().Be((422, "INVENTORY.BATCH_QUARANTINED"));
        var renamed = await Pharmacy.BatchAsync(medicine, 1, Today.AddDays(300), 5, "TYPO");
        var etag = (await Manager.GetAsync(BatchUrl(renamed))).ETag;
        Answer(await Manager.PatchAsync(BatchUrl(renamed) + "/metadata", new { batchNumber = "Q1", reason = Reason }, etag)).Should().Be((422, "INVENTORY.BATCH_QUARANTINED"));
    }

    [Fact] // FR-05-020: taking a receipt back sends the goods away, so quarantine does not stop it
    public async Task A_receipt_is_reversed_from_quarantine()
    {
        var medicine = await MedicineAsync();
        var received = Ok(await Keeper.PostAsync($"{Receipts}/{(await DraftAsync(Line(medicine, "Q1"))).Id}/post", key: Key()));
        var batch = received["lines"][0].GetProperty("batchId").GetGuid();
        Ok(await BlockAsync(batch));

        Ok(await Manager.PostAsync($"{Receipts}/{received.Id}/reverse", new { reason = Reason }, key: Key()));

        (await StockOfAsync(batch)).Should().Be((0, 0));
        (await StatusAsync(batch)).Should().Be("Quarantined", "the number stays blocked until its release");
    }
}
