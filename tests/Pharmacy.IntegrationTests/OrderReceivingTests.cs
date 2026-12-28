using System.Text.Json;
using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-12: goods receipts against a purchase order; the effect of a reversal on the order (US-05-07-AC4) and closing (US-05-11).</summary>
public sealed class OrderReceivingTests(TestPharmacy pharmacy) : PurchaseOrderTest(pharmacy)
{
    private object For(Guid order, params object[] lines) => For(order, Supplier, lines);

    private object For(Guid order, Guid supplier, params object[] lines) => new { supplierId = supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order, lines };

    private object Came(Guid medicine, int paid, decimal cost = 100m, int bonus = 0, string batch = "B1") => Line(medicine, batch, paid: paid, bonus: bonus, cost: cost, discount: 0);

    private async Task<Guid> SavedAsync(Guid order, params object[] lines) => Ok(await Keeper.PostAsync(Receipts, For(order, lines)), 201).Id;

    private Task<ApiResponse> PostAsync(Guid receipt, string? key = null) => Keeper.PostAsync($"{Receipts}/{receipt}/post", key: key ?? Guid.NewGuid().ToString());

    private async Task<ApiResponse> ReceivedAsync(Guid order, params object[] lines) => Ok(await PostAsync(await SavedAsync(order, lines)));

    private Task<ApiResponse> ReverseAsync(Guid receipt, string? key = null) => Manager.PostAsync($"{Receipts}/{receipt}/reverse", new { reason = "Duplicate entry of the delivery" }, key: key ?? Guid.NewGuid().ToString());

    private async Task<(string Status, int Paid, int Bonus, int Outstanding)> StateAsync(Guid order)
    {
        var o = await OrderAsync(order);
        return (o["status"].GetString()!, Lines(o)[0].GetProperty("receivedPaidPacks").GetInt32(), Lines(o)[0].GetProperty("receivedBonusPacks").GetInt32(), Lines(o)[0].GetProperty("outstandingPacks").GetInt32());
    }

    private Task<long> StockAsync(Guid medicine) => Pharmacy.ScalarAsync<long>("SELECT COALESCE(sum(on_hand), 0)::bigint FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine));

    [Fact] // US-05-12-AC1, TS-05-053 (CS-03)
    public async Task An_order_is_received_in_two_deliveries()
    {
        var medicine = await MedicineAsync(20);
        var order = await ApprovedAsync(Ordered(medicine, 10, 100.0000m, bonus: 1));
        var outstanding = Ok(await Keeper.GetAsync($"{Orders}/{order.Id}/receivable-lines"));
        (outstanding["number"].GetString(), Lines(outstanding)[0].GetProperty("outstandingPacks").GetInt32()).Should().Be((order["number"].GetString(), 10));

        var draft = Ok(await Keeper.PostAsync(Receipts, For(order.Id, Came(medicine, 4, 105m))), 201);
        (await StateAsync(order.Id)).Should().Be(("Approved", 0, 0, 10), "a draft receives nothing");
        var line = Lines(draft)[0].GetProperty("orderLine");
        (line.GetProperty("orderedPacks").GetInt32(), line.GetProperty("outstandingPacks").GetInt32(), line.GetProperty("priceDifference").GetDecimal(), line.GetProperty("priceDifferencePercent").GetDecimal()).Should().Be((10, 10, 5m, 5m));
        Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", For(order.Id, Came(medicine, 4)), draft.ETag));
        Ok(await Keeper.PostAsync($"{Receipts}/{draft.Id}/validate"));

        var first = Ok(await PostAsync(draft.Id));
        (first["totalNetAmount"].GetDecimal(), first["purchaseOrder"].GetProperty("number").GetString(), first["purchaseOrder"].GetProperty("status").GetString()).Should().Be((400.00m, order["number"].GetString(), "PartiallyReceived"));
        line = Lines(first)[0].GetProperty("orderLine");
        (line.GetProperty("receivedPacks").GetInt32(), line.GetProperty("outstandingPacks").GetInt32(), line.GetProperty("priceDifference").GetDecimal()).Should().Be((4, 6, 0m));
        (await StateAsync(order.Id)).Should().Be(("PartiallyReceived", 4, 0, 6));

        var second = await ReceivedAsync(order.Id, Came(medicine, 6, bonus: 1, batch: "B2"));
        second["totalNetAmount"].GetDecimal().Should().Be(600.00m);
        (await StateAsync(order.Id)).Should().Be(("Received", 10, 1, 0));
        (await StockAsync(medicine)).Should().Be(220);
        (await Pharmacy.MovementCountAsync(first.Id), await Pharmacy.MovementCountAsync(second.Id)).Should().Be((1, 1));

        var listed = (await Keeper.GetAsync($"{Receipts}?purchaseOrderId={order.Id}"))["items"].EnumerateArray().ToList();
        listed.Select(r => r.GetProperty("id").GetGuid()).Should().BeEquivalentTo([first.Id, second.Id]);
        listed.Should().OnlyContain(r => r.GetProperty("purchaseOrderNumber").GetString() == order["number"].GetString());
        Refused(await Keeper.PostAsync(Receipts, For(order.Id, Came(medicine, 1))), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");
        Refused(await Keeper.GetAsync($"{Orders}/{order.Id}/receivable-lines"), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");
    }

    [Fact] // US-05-12-AC2, TS-05-054
    public async Task More_than_the_tolerance_is_refused_without_a_trace()
    {
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        var order = (await ApprovedAsync(Ordered(medicine, 10), Ordered(other, 10))).Id;
        // Two batches of one medicine count together; the other line is not wrong.
        var draft = await SavedAsync(order, Came(medicine, 6), Came(other, 10), Came(medicine, 5, batch: "B2"));
        var before = await Pharmacy.SnapshotAsync();

        foreach (var refused in new[] { await Keeper.PostAsync($"{Receipts}/{draft}/validate"), await PostAsync(draft) })
        {
            Refused(refused, 422, "PROCUREMENT.OVER_RECEIPT_TOLERANCE_EXCEEDED");
            refused["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("lines[0].paidPacks", "lines[2].paidPacks");
        }

        (await Pharmacy.SnapshotAsync()).Should().BeEquivalentTo(before);
        (await StateAsync(order)).Should().Be(("Approved", 0, 0, 10));
        await WithAsync("/api/v1/settings/organization", "OverReceiptTolerancePercent", "10.00", "0.00", async () => Ok(await PostAsync(draft)));
        (await StateAsync(order)).Should().Be(("Received", 11, 0, 0));
    }

    [Fact] // BR-05-014, FR-05-035
    public async Task Bonus_packs_are_not_limited_and_do_not_complete_the_order()
    {
        var medicine = await MedicineAsync();
        var order = (await ApprovedAsync(Ordered(medicine, 2))).Id;

        var bonus = await ReceivedAsync(order, Came(medicine, 0, cost: 0, bonus: 50));

        Lines(bonus)[0].GetProperty("orderLine").GetProperty("priceDifference").ValueKind.Should().Be(JsonValueKind.Null);
        (await StateAsync(order)).Should().Be(("PartiallyReceived", 0, 50, 2));
        Refused(await DoAsync(order, "cancel", body: new { reason = Reason }), 422, "PROCUREMENT.PURCHASE_ORDER_HAS_RECEIPTS");
        await ReceivedAsync(order, Came(medicine, 2, batch: "B2"));
        (await StateAsync(order)).Should().Be(("Received", 2, 50, 0));
    }

    [Fact] // US-05-12-AC2, VR-05-019
    public async Task Supplier_branch_and_medicines_are_those_of_the_order()
    {
        var (medicine, stranger, supplier) = (await MedicineAsync(), await MedicineAsync(), await SupplierAsync());
        var order = (await ApprovedAsync(Ordered(medicine))).Id;
        var before = await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.goods_receipts");

        Refused(await Keeper.PostAsync(Receipts, For(order, supplier, Came(medicine, 1))), 422, "PROCUREMENT.PURCHASE_ORDER_MISMATCH");
        Refused(await Pharmacy.Owner.PostAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts", For(order, Came(medicine, 1))), 422, "PROCUREMENT.PURCHASE_ORDER_MISMATCH");
        var refused = await Keeper.PostAsync(Receipts, For(order, Came(medicine, 1), Came(stranger, 1)));
        Refused(refused, 422, "PROCUREMENT.PURCHASE_ORDER_LINE_MISMATCH");
        Codes(refused, "lines[1].medicineId").Should().Equal("PROCUREMENT.PURCHASE_ORDER_LINE_MISMATCH");
        Refused(await Keeper.PostAsync(Receipts, For(Guid.NewGuid(), Came(medicine, 1))), 404, "COMMON.NOT_FOUND");
        foreach (var notApproved in new[] { await CreatedAsync(Ordered(medicine)), await SubmittedAsync(Ordered(medicine)) })
        {
            Refused(await Keeper.PostAsync(Receipts, For(notApproved.Id, Came(medicine, 1))), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");
        }

        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.goods_receipts")).Should().Be(before);
    }

    [Fact] // US-05-11-AC1, US-05-11-AC2, TS-05-049, TS-05-050, E-08
    public async Task A_closed_or_cancelled_order_receives_nothing_more()
    {
        var medicine = await MedicineAsync();
        var order = (await ApprovedAsync(Ordered(medicine, 10))).Id;
        await ReceivedAsync(order, Came(medicine, 4));
        var (late, draft) = (await SavedAsync(order, Came(medicine, 6)), await ReadAsync(await SavedAsync(order, Came(medicine, 1))));
        Refused(await DoAsync(order, "cancel", body: new { reason = Reason }), 422, "PROCUREMENT.PURCHASE_ORDER_HAS_RECEIPTS");
        (await DoAsync(order, "close")).FieldError("reason").Should().Be("PROCUREMENT.REASON_REQUIRED");
        Refused(await DoAsync(order, "close", Keeper, new { reason = Reason }), 403, "IDENTITY.PERMISSION_DENIED");

        var closed = Ok(await DoAsync(order, "close", body: new { reason = Reason }));

        (closed["status"].GetString(), closed["closeReason"].GetString(), closed["closedBy"].GetGuid()).Should().Be(("Closed", Reason, Manager.Id));
        (await Pharmacy.AuditCountAsync("PROCUREMENT.PO_CLOSED", order), await NotifiedAsync(Keeper, "PO_CLOSED", order)).Should().Be((1, 1));
        Refused(await PostAsync(late), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");
        Refused(await Keeper.PostAsync(Receipts, For(order, Came(medicine, 1))), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");
        Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", For(order, Came(medicine, 2)), draft.ETag)); // what was typed can still be corrected
        (await StockAsync(medicine)).Should().Be(80);

        var cancelled = (await ApprovedAsync(Ordered(medicine))).Id;
        var waiting = await SavedAsync(cancelled, Came(medicine, 1));
        Ok(await DoAsync(cancelled, "cancel", body: new { reason = Reason }));
        Refused(await PostAsync(waiting), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");
        Refused(await Keeper.PostAsync($"{Receipts}/{waiting}/validate"), 409, "PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE");

        var complete = (await ApprovedAsync(Ordered(medicine, 1))).Id;
        await ReceivedAsync(complete, Came(medicine, 1));
        Ok(await DoAsync(complete, "close"))["closeReason"].ValueKind.Should().Be(JsonValueKind.Null, "nothing is missing");
    }

    [Fact] // US-05-07-AC4, TS-05-035
    public async Task A_reversal_gives_the_packs_back_to_the_order()
    {
        var medicine = await MedicineAsync();
        var order = (await ApprovedAsync(Ordered(medicine, 100))).Id;
        var (sixty, forty) = (await ReceivedAsync(order, Came(medicine, 60, bonus: 3)), await ReceivedAsync(order, Came(medicine, 40, batch: "B2")));
        (await StateAsync(order)).Should().Be(("Received", 100, 3, 0));

        var key = Guid.NewGuid().ToString();
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ReverseAsync(forty.Id, key)));
        answers.Should().OnlyContain(a => a.Status == 200);
        (await StateAsync(order)).Should().Be(("PartiallyReceived", 60, 3, 40), "the repeated request takes them back once");
        Ok(await ReverseAsync(sixty.Id));
        (await StateAsync(order)).Should().Be(("Approved", 0, 0, 100));
        (await StockAsync(medicine)).Should().Be(0);

        await ReceivedAsync(order, Came(medicine, 100));
        (await StateAsync(order)).Status.Should().Be("Received");
        var last = await ReceivedAsync((await ApprovedAsync(Ordered(medicine, 1))).Id, Came(medicine, 1));
        var closed = last["purchaseOrder"].GetProperty("id").GetGuid();
        Ok(await DoAsync(closed, "close"));
        Ok(await ReverseAsync(last.Id));
        (await StateAsync(closed)).Should().Be(("Closed", 0, 0, 1), "a closed order is not opened again");
    }

    [Fact] // US-05-12-AC1, NFR-05-006, E-07 (CS-03)
    public async Task Receipts_at_the_same_moment_never_exceed_the_order()
    {
        var medicine = await MedicineAsync();
        for (var i = 0; i < 6; i++)
        {
            var before = await StockAsync(medicine);
            var order = (await ApprovedAsync(Ordered(medicine, 10))).Id;
            var drafts = await Task.WhenAll(Enumerable.Range(0, 5).Select(n => SavedAsync(order, Came(medicine, 4, batch: $"R{i}{n}"))));

            var answers = await Task.WhenAll(drafts.Select(d => PostAsync(d)));

            answers.Select(a => a.Status).Should().BeEquivalentTo([200, 200, 422, 422, 422]);
            answers.Where(a => a.Status == 422).Should().OnlyContain(a => a.Code == "PROCUREMENT.OVER_RECEIPT_TOLERANCE_EXCEEDED");
            (await StateAsync(order)).Should().Be(("PartiallyReceived", 8, 0, 2));
            (await StockAsync(medicine) - before).Should().Be(160);
        }
    }

    [Fact] // E-08
    public async Task Of_a_posting_and_a_cancellation_at_the_same_moment_one_wins()
    {
        var medicine = await MedicineAsync();
        for (var i = 0; i < 8; i++)
        {
            var order = (await ApprovedAsync(Ordered(medicine))).Id;
            var draft = await SavedAsync(order, Came(medicine, 10, batch: $"C{i}"));

            var (post, cancel) = (PostAsync(draft), DoAsync(order, "cancel", body: new { reason = Reason }));
            var (posted, cancelled) = (await post, await cancel);

            (posted.Status, cancelled.Status).Should().BeOneOf([(200, 422), (409, 200)], posted.Text + cancelled.Text);
            (await StateAsync(order)).Should().Be(posted.Status == 200 ? ("Received", 10, 0, 0) : ("Cancelled", 0, 0, 10));
        }
    }

    [Fact] // CS-10, CS-11, FR-05-022
    public async Task A_failure_at_the_order_leaves_a_draft_and_the_repeated_request_posts_once()
    {
        var medicine = await MedicineAsync();
        var order = await ApprovedAsync(Ordered(medicine));
        var (draft, key) = (await ReadAsync(await SavedAsync(order.Id, Came(medicine, 10))), Guid.NewGuid().ToString());

        await Pharmacy.AssertNoTraceAsync(["procurement.purchase_order_lines", "procurement.purchase_orders", "platform.audit_logs"], async () =>
        {
            var failed = await PostAsync(draft.Id, key);
            (await ReadAsync(draft.Id)).Text.Should().Be(draft.Text);
            (await OrderAsync(order.Id)).Text.Should().Be(order.Text);
            if (failed.Status == 500) throw new InvalidOperationException("rolled back");
        });

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(draft.Id, key)));
        answers.Should().OnlyContain(a => a.Status == 200);
        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        (await StateAsync(order.Id)).Should().Be(("Received", 10, 0, 0));
    }

    [Fact] // US-05-04-AC5, FR-05-033
    public async Task With_the_setting_off_only_goods_of_an_order_are_received()
    {
        var medicine = await MedicineAsync();
        var order = (await ApprovedAsync(Ordered(medicine))).Id;
        await WithAsync("/api/v1/settings/organization", "AllowReceiptWithoutPurchaseOrder", false, true, async () =>
        {
            Refused(await PostAsync((await DraftAsync(Line(medicine))).Id), 422, "PROCUREMENT.PURCHASE_ORDER_REQUIRED");
            await ReceivedAsync(order, Came(medicine, 10));
        });
    }

    [Fact] // US-05-12-AC3, TS-05-055 (CS-07); every role and route: AuthorizationTests
    public async Task A_receipt_of_an_order_is_not_open_to_others()
    {
        var medicine = await MedicineAsync();
        var order = (await ApprovedAsync(Ordered(medicine))).Id;
        var receipt = await SavedAsync(order, Came(medicine, 1));
        var cashier = await Pharmacy.UserAsync("CASHIER");

        Refused(await cashier.GetAsync($"{Receipts}/{receipt}"), 403, "IDENTITY.PERMISSION_DENIED");
        Refused(await cashier.GetAsync($"{Orders}/{order}/receivable-lines"), 403, "IDENTITY.PERMISSION_DENIED");
        Refused(await Keeper.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts/{receipt}"), 403, "IDENTITY.BRANCH_ACCESS_DENIED");
        Refused(await Pharmacy.Owner.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/purchase-orders/{order}/receivable-lines"), 404, "COMMON.NOT_FOUND");
    }
}
