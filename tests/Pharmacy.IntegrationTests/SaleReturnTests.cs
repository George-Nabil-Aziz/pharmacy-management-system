using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// Returns, their refunds and approvals (US-06-21, US-06-22, US-06-23). After every test quantities, refunds, drawers, stock and
/// numbers must agree (AssertSalesAsync). Permission and branch checks (US-06-21-AC7, US-06-22-AC7, TS-06-128, TS-06-136): AuthorizationTests.
/// </summary>
public sealed class SaleReturnTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    public override Task InitializeAsync() => Pharmacy.PricesIncludeTaxAsync(false);

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private static (string?, decimal)[] Refunds(System.Text.Json.JsonElement refunds) => [.. refunds.EnumerateArray().Select(r => (r.GetProperty("method").GetString(), r.GetProperty("amount").GetDecimal()))];

    private Task<string> StatusAsync(Guid sale) => Pharmacy.ScalarAsync<string>("SELECT status FROM sales.sales WHERE id = @id", ("id", sale));

    private async Task<ApiResponse> SoldAsync(CashDrawer drawer, int packs = 2, decimal packPrice = 10, object[]? payments = null)
        => Completed(await drawer.SellAsync(packs * packPrice, [Line(await Pharmacy.InStockAsync(packs * 10, packPrice: packPrice), packs)], payments));

    private Task<ApiResponse> VoidAsync(TestUser user, Guid sale) => user.PostAsync(Pharmacy.Url($"/{sale}/void"), new { reason = "Wrong customer cart scanned" }, key: CashDrawer.NewKey());

    private Task<long> NotifiedAsync(TestUser user, string type, Guid returnId) => Pharmacy.ScalarAsync<long>(
        "SELECT count(*) FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id WHERE n.type = @t AND n.entity_id = @id AND r.user_id = @u", ("t", type), ("id", returnId), ("u", user.Id));

    /// <summary>Makes a sold line one of a controlled medicine: such a medicine cannot be sold yet (T-6.7), and sold lines are immutable.</summary>
    private Task ControlledAsync(Guid sale) => Pharmacy.ExecuteAsync("""
        ALTER TABLE sales.sale_lines DISABLE TRIGGER sale_lines_immutable;
        UPDATE sales.sale_lines SET is_controlled = true WHERE sale_id = @id;
        ALTER TABLE sales.sale_lines ENABLE TRIGGER sale_lines_immutable;
        """, ("id", sale));

    /// <summary>The first line of SPEC-06 §7.2: 20 tablets for 147.93 from two batches, sold together with others for 261.59, paid with card 100.00 and cash 161.59.</summary>
    private async Task<(CashDrawer Drawer, ApiResponse Sale, Guid B1, Guid B2)> WorkedExampleAsync()
    {
        var (drawer, cartId, today) = (await Pharmacy.DrawerAsync(), Guid.CreateVersion7(), (await Pharmacy.StockContextAsync()).BusinessDate);
        var (exempt, taxed) = (await Pharmacy.TaxAsync(0), await Pharmacy.TaxAsync(14));
        var a = await Pharmacy.InStockAsync(0, 10, 85.5m, exempt);
        var (b1, b2) = (await Pharmacy.BatchAsync(a, 12, today.AddDays(100), 6.25m), await Pharmacy.BatchAsync(a, 50, today.AddDays(200), 6.5m));
        var (b, c) = (await Pharmacy.InStockAsync(20, 20, 120, taxed), await Pharmacy.InStockAsync(50, 10, 12.345m, taxed));
        var sold = Completed(await drawer.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, cartId, overrideId = await drawer.User.GrantAsync(Pharmacy.Owner, cartId, 10), approvedDiscountPercent = 10,
            lines = new[] { Line(a, 2, discount: Percent(10)), Line(b, 7, "BaseUnit"), Line(c, 5) },
            invoiceDiscount = new { type = "Amount", value = 10 }, payments = new[] { Card(100, cardLast4: "4242"), Cash(200) }, expectedTotal = 261.59m,
        }, key: CashDrawer.NewKey()));
        return (drawer, sold, b1, b2);
    }

    [Fact] // US-06-21-AC1, US-06-23-AC1, TS-06-122
    public async Task The_returnable_quantities_are_shown_with_their_refund()
    {
        var (drawer, sale, _, _) = await WorkedExampleAsync();

        var returnable = await drawer.User.GetAsync(Pharmacy.Url($"/{sale.Id}/returnable"));

        returnable.Status.Should().Be(200, returnable.Text);
        var line = returnable["lines"][0];
        (line.GetProperty("returnableQuantityBaseUnits").GetInt32(), line.GetProperty("refundAmount").GetDecimal()).Should().Be((20, 147.93m));
        line.GetProperty("batches").EnumerateArray().Select(b => (b.GetProperty("returnableQuantityBaseUnits").GetInt32(), b.GetProperty("refundAmount").GetDecimal())).Should().Equal([(8, 59.17m), (12, 88.76m)], "the latest expiry comes back first");
        returnable["refundTotal"].GetDecimal().Should().Be(261.59m);
        Refunds(returnable["refunds"]).Should().Equal(("Cash", 161.59m), ("Card", 100));
        returnable["refunds"][1].GetProperty("cardLast4").GetString().Should().Be("4242");
        returnable["outOfWindow"].GetBoolean().Should().BeFalse();

        var quote = await drawer.User.PostAsync(Pharmacy.Url($"/{sale.Id}/return-quote"), new { lines = new[] { sale.Back(10) } });
        quote.Status.Should().Be(200, quote.Text);
        quote["refundTotal"].GetDecimal().Should().Be(73.97m);
        quote["approvalReasons"].GetArrayLength().Should().Be(0);
        (await drawer.User.GetAsync(Pharmacy.Url($"/{Guid.NewGuid()}/returnable"))).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-06-21-AC2, AC3, TS-06-123, TS-06-124 (CS-05)
    public async Task A_line_comes_back_in_two_returns_for_exactly_what_was_paid()
    {
        var (drawer, sale, b1, b2) = await WorkedExampleAsync();
        var year = (await Pharmacy.StockContextAsync()).BusinessDate.Year;

        var first = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]));

        first["returnNumber"].GetString().Should().MatchRegex($"^CAI01-RET-{year}-[0-9]{{6}}$");
        (first["status"].GetString(), first["refundTotal"].GetDecimal(), first["reason"].GetString()).Should().Be(("Completed", 73.97m, "Customer changed mind"));
        first["lines"].EnumerateArray().Select(l => (l.GetProperty("batchId").GetGuid(), l.GetProperty("quantityBaseUnits").GetInt32(), l.GetProperty("disposition").GetString()))
            .Should().Equal((b2, 8, "PendingInspection"), (b1, 2, "PendingInspection"));
        Refunds(first["refunds"]).Should().Equal(("Cash", 73.97m));
        (await Pharmacy.MovementCountAsync(first.Id)).Should().Be(0, "nothing is back on the shelf yet");
        (await drawer.LedgerSumAsync()).Should().Be(161.59m - 73.97m);
        (await Pharmacy.AuditCountAsync("SALES.RETURN_COMPLETED", first.Id)).Should().Be(1);
        (await Pharmacy.AuditCountAsync("SALES.REFUND_ISSUED", first["refunds"][0].GetProperty("id").GetGuid())).Should().Be(1);
        (await StatusAsync(sale.Id)).Should().Be("PartiallyReturned");

        var refused = await Pharmacy.RefusedAsync(422, "SALES.RETURN_QUANTITY_EXCEEDED", () => drawer.ReturnAsync(sale.Id, [sale.Back(11)]));
        refused["returnableQuantityBaseUnits"].GetInt32().Should().Be(10);

        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]))["refundTotal"].GetDecimal().Should().Be(73.96m);
        (await StatusAsync(sale.Id)).Should().Be("PartiallyReturned", "the other lines are still sold");

        // Cash paid 161.59, of which 147.93 went back: the rest goes back to the card (US-06-23 edge case).
        await Pharmacy.RefusedAsync(422, "SALES.CARD_REFERENCE_REQUIRED", () => drawer.ReturnAsync(sale.Id, [sale.Back(7, 1), sale.Back(50, 2)]));
        var last = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(7, 1), sale.Back(50, 2)], [CashRefund(13.66m), CardRefund(100)]));
        last["refundTotal"].GetDecimal().Should().Be(113.66m);
        last["taxRefundTotal"].GetDecimal().Should().Be(13.96m);
        (await StatusAsync(sale.Id)).Should().Be("Returned");
        (await drawer.LedgerSumAsync()).Should().Be(0);

        await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_RETURNABLE", () => drawer.ReturnAsync(sale.Id, [sale.Back(1)]));
        (await drawer.User.GetAsync(Pharmacy.Url($"/{sale.Id}/returnable"))).Code.Should().Be("SALES.SALE_NOT_RETURNABLE");
        var detail = await drawer.User.GetAsync(Pharmacy.Url($"/{sale.Id}"));
        detail["returns"].EnumerateArray().Select(r => r.GetProperty("refundTotal").GetDecimal()).Should().Equal([73.97m, 73.96m, 113.66m], "US-06-18-AC3");
    }

    [Fact] // US-06-21 edge case, SPEC-06 §13 case 11, VR-06-031, VR-06-033
    public async Task The_batch_can_be_chosen_and_wrong_requests_are_refused()
    {
        var (drawer, sale, b1, _) = await WorkedExampleAsync();
        var batches = sale["lines"][0].GetProperty("batches").EnumerateArray().ToDictionary(b => b.GetProperty("batchId").GetGuid(), b => b.GetProperty("id").GetGuid());
        var chosen = sale.Back(5, allocationId: batches[b1]);

        await Pharmacy.RefusedAsync(422, "SALES.RETURN_QUANTITY_EXCEEDED", () => drawer.ReturnAsync(sale.Id, [sale.Back(13, allocationId: batches[b1])]));
        async Task<string?> FieldAsync(string field, Func<Task<ApiResponse>> request) => (await Pharmacy.RefusedAsync(400, "COMMON.VALIDATION_FAILED", request)).FieldError(field);
        (await FieldAsync("lines", () => drawer.ReturnAsync(sale.Id, []))).Should().Be("COMMON.REQUIRED");
        (await FieldAsync("reason", () => drawer.ReturnAsync(sale.Id, [chosen], reason: "no"))).Should().Be("SALES.NOTE_INVALID");
        (await FieldAsync("lines[0].quantityBaseUnits", () => drawer.ReturnAsync(sale.Id, [sale.Back(0)]))).Should().Be("SALES.INVALID_QUANTITY");
        (await FieldAsync("lines[1].allocationId", () => drawer.ReturnAsync(sale.Id, [chosen, sale.Back(5)]))).Should().Be("COMMON.VALUE_INVALID");
        (await FieldAsync("lines[0].saleLineId", () => drawer.ReturnAsync(sale.Id, [sale.Back(1, allocationId: Guid.NewGuid())]))).Should().Be("COMMON.REFERENCE_NOT_FOUND");
        (await FieldAsync("refunds", () => drawer.ReturnAsync(sale.Id, [chosen], [CashRefund(1)]))).Should().Be("SALES.REFUND_TOTAL_INVALID");

        var done = Completed(await drawer.ReturnAsync(sale.Id, [chosen]));
        done["lines"].EnumerateArray().Should().ContainSingle().Which.GetProperty("batchId").GetGuid().Should().Be(b1);
    }

    [Fact] // US-06-21-AC4, TS-06-125 (CS-05)
    public async Task Simultaneous_returns_never_return_more_than_was_sold()
    {
        var (first, second) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync());
        for (var run = 0; run < 4; run++)
        {
            var sale = await SoldAsync(first);
            await SoldAsync(second);

            var answers = await Task.WhenAll(first.ReturnAsync(sale.Id, [sale.Back(15)]), second.ReturnAsync(sale.Id, [sale.Back(15)]));

            answers.Select(a => a.Status).Order().Should().Equal(201, 422);
            answers.Single(a => a.Status == 422).Code.Should().Be("SALES.RETURN_QUANTITY_EXCEEDED");
        }

        // Small parts by many users: exactly the sold quantity comes back, for exactly the total.
        var many = await SoldAsync(first, 1);
        await SoldAsync(second);
        var parts = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => (i % 2 == 0 ? first : second).ReturnAsync(many.Id, [many.Back(2)])));
        parts.Count(p => p.Status == 201).Should().Be(5);
        parts.Where(p => p.Status != 201).Should().OnlyContain(p => p.Code == "SALES.SALE_NOT_RETURNABLE" || p.Code == "SALES.RETURN_QUANTITY_EXCEEDED");
        parts.Where(p => p.Status == 201).Sum(p => p["refundTotal"].GetDecimal()).Should().Be(10);
        (await StatusAsync(many.Id)).Should().Be("Returned");
    }

    [Fact] // US-06-20-AC4, TS-06-117
    public async Task A_void_and_a_return_of_the_same_sale_never_both_succeed()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        for (var run = 0; run < 8; run++)
        {
            var sale = await SoldAsync(drawer);
            Task<ApiResponse> Return() => drawer.ReturnAsync(sale.Id, [sale.Back(5)]);
            Task<ApiResponse> Void() => VoidAsync(manager, sale.Id);

            var answers = run % 2 == 0 ? await Task.WhenAll(Return(), Void()) : await Task.WhenAll(Void(), Return());

            answers.Count(a => a.Status is 200 or 201).Should().Be(1, string.Join('\n', answers.Select(a => a.Text)));
            answers.Single(a => a.Status is not (200 or 201)).Code.Should().BeOneOf("SALES.SALE_NOT_VOIDABLE", "SALES.SALE_NOT_RETURNABLE");
            (await StatusAsync(sale.Id)).Should().Be(answers.Single(a => a.Status is 200 or 201).Status == 200 ? "Voided" : "PartiallyReturned");
        }
    }

    [Fact] // US-06-20-AC3 (returns), TS-06-116, BR-06-017
    public async Task A_sale_with_a_return_cannot_be_voided_until_the_return_is_rejected()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var (returned, waiting) = (await SoldAsync(drawer), await SoldAsync(drawer));
        Completed(await drawer.ReturnAsync(returned.Id, [returned.Back(5)]));
        await ControlledAsync(waiting.Id);
        var pending = Completed(await drawer.ReturnAsync(waiting.Id, [waiting.Back(5)]));

        foreach (var sale in new[] { returned.Id, waiting.Id })
        {
            (await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_VOIDABLE", () => VoidAsync(manager, sale)))["reason"].GetString().Should().Be("HasReturns");
        }

        (await manager.RejectAsync(pending.Id)).Status.Should().Be(200);
        (await VoidAsync(manager, waiting.Id)).Status.Should().Be(200);
        await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_RETURNABLE", () => drawer.ReturnAsync(waiting.Id, [waiting.Back(5)]));
    }

    [Fact] // US-06-21-AC5, US-06-22-AC5 (reason), TS-06-126, TS-06-134
    public async Task The_window_the_sale_and_the_session_are_checked()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var (sale, voided) = (await SoldAsync(drawer), await SoldAsync(drawer));
        (await VoidAsync(manager, voided.Id)).Status.Should().Be(200);

        await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_RETURNABLE", () => drawer.ReturnAsync(voided.Id, [voided.Back(1)]));
        await Pharmacy.RefusedAsync(409, "SALES.CASH_SESSION_NOT_OPEN", () => drawer.User.PostAsync(Pharmacy.ReturnUrl(), new { saleId = sale.Id, lines = new[] { sale.Back(1) }, reason = "Customer changed mind" }, key: CashDrawer.NewKey()));

        await Pharmacy.OnBusinessDateAsync(sale.Id, -15);
        await Pharmacy.RefusedAsync(422, "SALES.RETURN_WINDOW_EXPIRED", () => drawer.ReturnAsync(sale.Id, [sale.Back(1)]));
        var quote = await drawer.User.PostAsync(Pharmacy.Url($"/{sale.Id}/return-quote"), new { lines = new[] { sale.Back(1) } });
        quote["approvalReasons"].EnumerateArray().Select(r => r.GetString()).Should().Equal("OutsideWindow");
        var approval = await drawer.User.GrantAsync(manager, quote["requiredOverride"]);
        await Pharmacy.RefusedAsync(422, "SALES.RETURN_WINDOW_EXPIRED", () => drawer.ReturnAsync(sale.Id, [sale.Back(1)], approvalOverrideId: approval));

        var late = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(1)], overrideReason: "Customer was in hospital", approvalOverrideId: approval));
        (late["status"].GetString(), late["outOfWindow"].GetBoolean(), late["overrideReason"].GetString()).Should().Be(("Completed", true, "Customer was in hospital"));

        await Pharmacy.OnBusinessDateAsync(sale.Id, 1);
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(1)]))["outOfWindow"].GetBoolean().Should().BeFalse("day 14 is still in the window");
        (await drawer.CloseAsync(await drawer.LedgerSumAsync())).Status.Should().Be(200);
        await Pharmacy.RefusedAsync(409, "SALES.CASH_SESSION_NOT_OPEN", () => drawer.ReturnAsync(sale.Id, [sale.Back(1)]));
    }

    [Fact] // US-06-21-AC6, TS-06-127 (CS-11), also with simultaneous requests
    public async Task A_repeated_return_has_one_effect()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var (sale, key) = (await SoldAsync(drawer), CashDrawer.NewKey());

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => drawer.ReturnAsync(sale.Id, [sale.Back(5)], key: key)));

        answers.Should().OnlyContain(a => a.Status == 201);
        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        (await drawer.LedgerSumAsync()).Should().Be(15);
        await Pharmacy.RefusedAsync(422, "COMMON.IDEMPOTENCY_KEY_REUSED", () => drawer.ReturnAsync(sale.Id, [sale.Back(6)], key: key));
    }

    [Fact] // BR-06-021, FR-06-048: 2.12 with 0.26 tax for 18 units, where every single refund is rounded
    public async Task A_cheap_taxed_line_comes_back_unit_by_unit()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var sale = await drawer.SoldAsync(2.12m, Line(await Pharmacy.InStockAsync(18, 18, 1.86m, await Pharmacy.TaxAsync(14))));
        sale["taxAmount"].GetDecimal().Should().Be(0.26m);

        var (amount, tax) = (0m, 0m);
        for (var i = 0; i < 18; i++)
        {
            var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(1)]));
            amount += done["refundTotal"].GetDecimal();
            tax += done["taxRefundTotal"].GetDecimal();
        }

        (amount, tax, await StatusAsync(sale.Id)).Should().Be((2.12m, 0.26m, "Returned"));
    }

    [Fact] // US-06-21 edge case: a free line
    public async Task A_free_line_comes_back_without_a_refund()
    {
        var drawer = await CashDrawer.OpenAsync(Pharmacy.Owner);
        var sale = Completed(await drawer.SellAsync(0, [Line(await Pharmacy.InStockAsync(10), discount: Percent(100))], []));

        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]));

        (done["refundTotal"].GetDecimal(), done["refunds"].GetArrayLength()).Should().Be((0, 0));
        (await StatusAsync(sale.Id)).Should().Be("Returned");
        (await drawer.CloseAsync(0)).Status.Should().Be(200);
    }

    [Fact] // TS-06-129 (CS-10): with an approval, both refund methods and a restock, so that every table is written
    public async Task A_failure_at_any_write_leaves_nothing_and_the_same_key_succeeds_later()
    {
        await Pharmacy.SetAsync("/api/v1/settings/organization", "AllowDirectRestockOnReturn", true);
        var (manager, other, key) = (await Pharmacy.DrawerAsync(SystemRoles.Manager), await Pharmacy.UserAsync(SystemRoles.Manager), CashDrawer.NewKey());
        var sale = await SoldAsync(manager, payments: [Card(5), Cash(15)]);
        await ControlledAsync(sale.Id);
        var lines = new[] { sale.Back(20, disposition: "Restocked") };
        var required = (await manager.User.PostAsync(Pharmacy.Url($"/{sale.Id}/return-quote"), new { lines }))["requiredOverride"];
        var approval = await manager.User.GrantAsync(other, required);

        await Pharmacy.AssertNoTraceAsync(
            [
                "platform.idempotency_records", "identity.manager_overrides", "sales.sales_returns", "sales.sales_return_lines", "sales.sale_line_allocations", "sales.sale_lines", "inventory.stock_movements",
                "inventory.batch_balances", "sales.refunds", "sales.cash_movements", "org.document_sequences", "sales.sales", "platform.audit_logs",
            ], async () =>
            {
                var failed = await manager.ReturnAsync(sale.Id, lines, [CashRefund(15), CardRefund(5)], key, approvalOverrideId: approval);
                failed.Status.Should().Be(500, failed.Text);
                throw new InvalidOperationException(failed.Code);
            });

        Completed(await manager.ReturnAsync(sale.Id, lines, [CashRefund(15), CardRefund(5)], key, approvalOverrideId: approval));
        await Pharmacy.SetAsync("/api/v1/settings/organization", "AllowDirectRestockOnReturn", false);
    }

    [Fact] // US-06-22-AC1, TS-06-130, SPEC-06 §13 cases 18: the approval is for this return only and is used once
    public async Task A_manager_approves_a_large_return_at_the_pos()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var sale = await SoldAsync(drawer, 2, 1200);
        var quote = await drawer.User.PostAsync(Pharmacy.Url($"/{sale.Id}/return-quote"), new { lines = new[] { sale.Back(10) } });
        quote["approvalReasons"].EnumerateArray().Select(r => r.GetString()).Should().Equal("AmountAboveThreshold");
        var approval = await drawer.User.GrantAsync(manager, quote["requiredOverride"]);

        await Pharmacy.RefusedAsync(422, "SALES.OVERRIDE_INVALID", () => drawer.ReturnAsync(sale.Id, [sale.Back(11)], approvalOverrideId: approval));
        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)], approvalOverrideId: approval));

        (done["status"].GetString(), done["approval"].GetProperty("approvedByUserId").GetGuid(), done["cashSessionId"].GetGuid()).Should().Be(("Completed", manager.Id, drawer.Id));
        (await drawer.LedgerSumAsync()).Should().Be(1200);
        (await Pharmacy.ScalarAsync<string>("SELECT after_json->>'approvedBy' FROM platform.audit_logs WHERE action = 'SALES.RETURN_APPROVED' AND entity_id = @id", ("id", done.Id))).Should().Be(manager.Id.ToString());
        await Pharmacy.RefusedAsync(422, "SALES.OVERRIDE_INVALID", () => drawer.ReturnAsync(sale.Id, [sale.Back(10)], approvalOverrideId: approval));

        var small = await SoldAsync(drawer, 1, 1000);
        Completed(await drawer.ReturnAsync(small.Id, [small.Back(10)]))["approval"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "1,000.00 is not above the limit");
    }

    private Task<ApiResponse> QuoteAsync(CashDrawer drawer, ApiResponse sale, int units) => drawer.User.PostAsync(Pharmacy.Url($"/{sale.Id}/return-quote"), new { lines = new[] { sale.Back(units) } });

    private static string[] Reasons(ApiResponse quote) => [.. quote["approvalReasons"].EnumerateArray().Select(r => r.GetString()!)];

    [Fact] // US-06-22-AC8, BR-06-022, TS-06-180: the limit is 1,000.00
    public async Task The_returns_of_a_sale_are_added_up_for_the_approval_limit()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var sale = await SoldAsync(drawer, 3, 500);
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]))["status"].GetString().Should().Be("Completed");

        Reasons(await QuoteAsync(drawer, sale, 11)).Should().Equal("AmountAboveThreshold");
        var atTheLimit = await QuoteAsync(drawer, sale, 10);
        Reasons(atTheLimit).Should().BeEmpty("500.00 and 500.00 are exactly the limit");
        atTheLimit["otherReturnsTotal"].GetDecimal().Should().Be(500);
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]))["status"].GetString().Should().Be("Completed");

        var above = await QuoteAsync(drawer, sale, 1);
        Reasons(above).Should().Equal("AmountAboveThreshold");
        (above["refundTotal"].GetDecimal(), above["otherReturnsTotal"].GetDecimal()).Should().Be((50, 1000));
        var waiting = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(1)]));
        waiting["status"].GetString().Should().Be("PendingApproval");
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl($"/{waiting.Id}")))["otherReturnsTotal"].GetDecimal().Should().Be(1000, "the approver sees why 50.00 needs an approval");

        var other = await SoldAsync(drawer, 1, 500);
        Reasons(await QuoteAsync(drawer, other, 10)).Should().BeEmpty("the returns of another sale do not count");
    }

    [Fact] // US-06-22-AC8
    public async Task Waiting_returns_count_for_the_limit_and_rejected_ones_do_not()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var sale = await SoldAsync(drawer, 5, 500);
        var waiting = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(22)]));
        waiting["status"].GetString().Should().Be("PendingApproval");
        Reasons(await QuoteAsync(drawer, sale, 1)).Should().Equal("AmountAboveThreshold");

        (await manager.RejectAsync(waiting.Id)).Status.Should().Be(200);

        var quote = await QuoteAsync(drawer, sale, 20);
        (Reasons(quote).Length, quote["otherReturnsTotal"].GetDecimal()).Should().Be((0, 0m));
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(20)]))["status"].GetString().Should().Be("Completed");
    }

    [Fact] // US-06-22-AC8: each return alone is below the limit
    public async Task Of_two_simultaneous_returns_the_one_that_passes_the_limit_waits()
    {
        var (first, second) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync());
        await SoldAsync(second, 1, 5000);
        for (var run = 0; run < 6; run++)
        {
            var sale = await SoldAsync(first, 2, 900);

            var answers = await Task.WhenAll(first.ReturnAsync(sale.Id, [sale.Back(10)]), second.ReturnAsync(sale.Id, [sale.Back(10)]));

            answers.Select(a => Completed(a)["status"].GetString()).Order().Should().Equal("Completed", "PendingApproval");
        }
    }

    [Fact] // US-06-22-AC8, US-06-22-AC1: the manager approved the sum that was shown
    public async Task An_approval_does_not_cover_a_return_that_arrived_after_it()
    {
        var (manager, drawer, other) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync());
        var sale = await SoldAsync(drawer, 3, 600);
        await SoldAsync(other, 1, 900);
        Reasons(await QuoteAsync(drawer, sale, 10)).Should().BeEmpty();
        Completed(await other.ReturnAsync(sale.Id, [sale.Back(10)]))["status"].GetString().Should().Be("Completed");

        var quote = await QuoteAsync(drawer, sale, 10);
        Reasons(quote).Should().Equal(["AmountAboveThreshold"], "the quote says what the return would do now");
        var approval = await drawer.User.GrantAsync(manager, quote["requiredOverride"]);
        Completed(await other.ReturnAsync(sale.Id, [sale.Back(5)]))["status"].GetString().Should().Be("Completed", "900.00 is not above the limit");
        var refused = await Pharmacy.RefusedAsync(422, "SALES.OVERRIDE_INVALID", () => drawer.ReturnAsync(sale.Id, [sale.Back(10)], approvalOverrideId: approval));

        var again = await QuoteAsync(drawer, sale, 10);
        (again["refundTotal"].GetDecimal(), again["otherReturnsTotal"].GetDecimal()).Should().Be((600, 900));
        refused["requiredOverride"].GetProperty("contextHash").GetString().Should().Be(again["requiredOverride"].GetProperty("contextHash").GetString(), "the quote and the return agree");
        var renewed = await drawer.User.GrantAsync(manager, again["requiredOverride"]);
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)], approvalOverrideId: renewed))["status"].GetString().Should().Be("Completed");
    }

    [Fact] // FR-06-050, US-06-23-AC1
    public async Task A_waiting_return_says_how_the_sale_was_paid()
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(30, packPrice: 1200));
        var sale = Completed(await drawer.SellAsync(2400, [Line(medicine, 2)], [Card(2100, cardLast4: "4242"), Cash(300)]));
        var waiting = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]));

        var shown = await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl($"/{waiting.Id}"));

        shown["suggestedRefunds"].EnumerateArray().Select(r => (r.GetProperty("method").GetString(), r.GetProperty("amount").GetDecimal(), r.GetProperty("cardLast4").GetString()))
            .Should().Equal(("Cash", 300m, null), ("Card", 900m, "4242"));
        CardsLeft(shown).Should().Equal((2100m, "4242"));
        (await Pharmacy.Owner.RejectAsync(waiting.Id)).Status.Should().Be(200);
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl($"/{waiting.Id}"))).Body.TryGetProperty("suggestedRefunds", out _).Should().BeFalse();
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl($"/{waiting.Id}"))).Body.TryGetProperty("refundableCards", out _).Should().BeFalse();
    }

    [Fact] // US-06-22-AC2, AC3, TS-06-131, TS-06-132 (CS-11)
    public async Task A_large_return_waits_and_the_approver_pays_it()
    {
        var (drawer, manager) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync(SystemRoles.Manager));
        var sale = await SoldAsync(drawer, 2, 1200);

        var waiting = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]));

        (waiting["status"].GetString(), waiting["returnNumber"].ValueKind, waiting["refunds"].GetArrayLength()).Should().Be(("PendingApproval", System.Text.Json.JsonValueKind.Null, 0));
        (await drawer.LedgerSumAsync()).Should().Be(2400);
        (await StatusAsync(sale.Id)).Should().Be("Completed");
        (await NotifiedAsync(manager.User, "RETURN_PENDING_APPROVAL", waiting.Id), await NotifiedAsync(drawer.User, "RETURN_PENDING_APPROVAL", waiting.Id)).Should().Be((1, 0));
        await Pharmacy.RefusedAsync(422, "SALES.RETURN_QUANTITY_EXCEEDED", () => drawer.ReturnAsync(sale.Id, [sale.Back(11)]));
        (await manager.User.GetAsync(Pharmacy.ReturnUrl($"?status=PendingApproval&saleId={sale.Id}")))["items"].EnumerateArray().Should().ContainSingle().Which.GetProperty("id").GetGuid().Should().Be(waiting.Id);

        // The money comes from the approver's drawer, which has none yet, and from no other one.
        await Pharmacy.RefusedAsync(422, "SALES.REFUND_EXCEEDS_CASH_AVAILABLE", () => manager.ApproveAsync(waiting.Id));
        await Pharmacy.RefusedAsync(403, "SALES.CASH_SESSION_NOT_OWNED", () => drawer.ApproveAsync(waiting.Id, by: manager.User));
        await Pharmacy.RefusedAsync(409, "SALES.CASH_SESSION_NOT_OPEN", () => manager.User.PostAsync(Pharmacy.ReturnUrl($"/{waiting.Id}/approve"), new { }, key: CashDrawer.NewKey()));
        await SoldAsync(manager, 1, 1200);
        var key = CashDrawer.NewKey();
        var approved = await manager.ApproveAsync(waiting.Id, key: key);

        approved.Status.Should().Be(200, approved.Text);
        (approved["status"].GetString(), approved["approval"].GetProperty("approvedByUserId").GetGuid(), approved["cashSessionId"].GetGuid()).Should().Be(("Completed", manager.User.Id, manager.Id));
        approved["returnNumber"].GetString().Should().NotBeNull();
        (await manager.LedgerSumAsync(), await drawer.LedgerSumAsync()).Should().Be((0, 2400));
        (await StatusAsync(sale.Id)).Should().Be("PartiallyReturned");
        (await Pharmacy.AuditCountAsync("SALES.RETURN_APPROVED", waiting.Id)).Should().Be(1);

        (await manager.ApproveAsync(waiting.Id, key: key)).Text.Should().Be(approved.Text);
        await Pharmacy.RefusedAsync(409, "SALES.RETURN_NOT_PENDING", () => manager.ApproveAsync(waiting.Id));
        await Pharmacy.RefusedAsync(409, "SALES.RETURN_NOT_PENDING", () => manager.User.RejectAsync(waiting.Id));
    }

    [Fact] // US-06-22-AC4, AC6, TS-06-133, TS-06-135
    public async Task A_rejected_return_gives_its_quantities_back()
    {
        var (drawer, manager) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync(SystemRoles.Manager));
        var sale = await SoldAsync(drawer);
        await ControlledAsync(sale.Id);
        var waiting = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(20)]));
        waiting["status"].GetString().Should().Be("PendingApproval", "a controlled medicine always needs an approval");
        (await manager.User.RejectAsync(waiting.Id, "too short")).FieldError("reason").Should().Be("SALES.REASON_REQUIRED");

        var rejected = await manager.User.RejectAsync(waiting.Id);

        rejected.Status.Should().Be(200, rejected.Text);
        (rejected["status"].GetString(), rejected["rejection"].GetProperty("reason").GetString()).Should().Be(("Rejected", "Medicine opened, not returnable"));
        (await NotifiedAsync(drawer.User, "RETURN_REJECTED", waiting.Id), await NotifiedAsync(manager.User, "RETURN_REJECTED", waiting.Id)).Should().Be((1, 0), "only the cashier who created it is told");
        (await Pharmacy.AuditCountAsync("SALES.RETURN_REJECTED", waiting.Id)).Should().Be(1);
        await Pharmacy.RefusedAsync(409, "SALES.RETURN_NOT_PENDING", () => manager.ApproveAsync(waiting.Id));
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(20)])).Id.Should().NotBe(waiting.Id);
    }

    [Fact] // US-06-22 edge case, TS-06-133
    public async Task Approve_and_reject_at_the_same_time_decide_once()
    {
        var (drawer, manager) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync(SystemRoles.Manager));
        await SoldAsync(manager, 10);
        for (var run = 0; run < 6; run++)
        {
            var sale = await SoldAsync(drawer);
            await ControlledAsync(sale.Id);
            var waiting = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(5)]));

            var answers = await Task.WhenAll(manager.ApproveAsync(waiting.Id), Pharmacy.Owner.RejectAsync(waiting.Id), manager.ApproveAsync(waiting.Id));

            answers.Select(a => a.Status).Order().Should().Equal(200, 409, 409);
            answers.Where(a => a.Status == 409).Should().OnlyContain(a => a.Code == "SALES.RETURN_NOT_PENDING");
        }
    }

    [Fact] // US-06-22-AC5, TS-06-134
    public async Task Nobody_decides_about_their_own_return()
    {
        var (manager, other) = (await Pharmacy.DrawerAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync(SystemRoles.Manager));
        var sale = await SoldAsync(manager);
        await ControlledAsync(sale.Id);
        var waiting = Completed(await manager.ReturnAsync(sale.Id, [sale.Back(5)]));

        await Pharmacy.RefusedAsync(403, "SALES.SELF_APPROVAL_NOT_ALLOWED", () => manager.ApproveAsync(waiting.Id));
        await Pharmacy.RefusedAsync(403, "SALES.SELF_APPROVAL_NOT_ALLOWED", () => manager.User.RejectAsync(waiting.Id));

        await SoldAsync(other);
        (await other.ApproveAsync(waiting.Id)).Status.Should().Be(200);
        (await other.ApproveAsync(Guid.NewGuid())).Code.Should().Be("COMMON.NOT_FOUND");
        (await Pharmacy.Owner.PostAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/sales-returns/{waiting.Id}/reject", new { reason = "Medicine opened, not returnable" }, key: CashDrawer.NewKey())).Status.Should().Be(404);
    }

    [Fact] // US-06-23-AC2, AC3, AC6, TS-06-138, TS-06-139, TS-06-142
    public async Task Refunds_need_cash_in_the_own_drawer_or_a_card_reference()
    {
        var (seller, drawer) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync());
        var (cash, card) = (await SoldAsync(seller), await SoldAsync(seller, payments: [Card(20)]));

        await SoldAsync(drawer, 1, 4);
        await Pharmacy.RefusedAsync(422, "SALES.REFUND_EXCEEDS_CASH_AVAILABLE", () => drawer.ReturnAsync(cash.Id, [cash.Back(5)]));
        await Pharmacy.RefusedAsync(403, "SALES.CASH_SESSION_NOT_OWNED", () => seller.ReturnAsync(cash.Id, [cash.Back(1)], by: drawer.User));
        await Pharmacy.RefusedAsync(422, "SALES.CARD_REFERENCE_REQUIRED", () => drawer.ReturnAsync(card.Id, [card.Back(5)], [CardRefund(5, null)]));

        Completed(await drawer.ReturnAsync(card.Id, [card.Back(5)], [CardRefund(5)]));
        (await drawer.LedgerSumAsync()).Should().Be(4, "a card refund takes no cash");
    }

    private static (decimal, string?)[] CardsLeft(ApiResponse answer) => [.. answer["refundableCards"].EnumerateArray().Select(c => (c.GetProperty("amount").GetDecimal(), c.GetProperty("cardLast4").GetString()))];

    [Fact] // FR-06-050, US-06-23-AC1, AC3
    public async Task A_sale_paid_with_two_cards_is_refunded_to_each_of_them()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var sale = await SoldAsync(drawer, 1, 100, [Card(30, "PAID0001", "1111"), Card(70, "PAID0002", "2222")]);
        CardsLeft(await QuoteAsync(drawer, sale, 5)).Should().Equal((30m, "1111"), (70m, "2222"));

        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(5)], [CardRefund(30, "BACK0001"), CardRefund(20, "BACK0002")]));

        done["refunds"].EnumerateArray().Select(r => (r.GetProperty("amount").GetDecimal(), r.GetProperty("terminalReference").GetString())).Should().Equal((30m, "BACK0001"), (20m, "BACK0002"));
        CardsLeft(await QuoteAsync(drawer, sale, 5)).Should().Equal((0m, "1111"), (50m, "2222"));
    }

    [Fact] // US-06-23-AC4, TS-06-140
    public async Task Another_refund_method_needs_the_approval_of_a_manager()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var sale = await SoldAsync(drawer, 1, 100, [Card(100)]);
        await SoldAsync(drawer, 1, 100);

        var refused = await Pharmacy.RefusedAsync(422, "SALES.REFUND_METHOD_NOT_ALLOWED", () => drawer.ReturnAsync(sale.Id, [sale.Back(6)], [CashRefund(60)]));
        var approval = await drawer.User.GrantAsync(manager, refused["requiredOverride"]);
        await Pharmacy.RefusedAsync(422, "SALES.OVERRIDE_INVALID", () => drawer.ReturnAsync(sale.Id, [sale.Back(7)], [CashRefund(70)], refundMethodOverrideId: approval));
        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(6)], [CashRefund(60)], refundMethodOverrideId: approval));

        Refunds(done["refunds"]).Should().Equal(("Cash", 60));
        (await Pharmacy.ScalarAsync<string>("SELECT after_json->>'methodApprovedBy' FROM platform.audit_logs WHERE action = 'SALES.REFUND_ISSUED' AND entity_id = @id", ("id", done["refunds"][0].GetProperty("id").GetGuid())))
            .Should().Be(manager.Id.ToString());
        (await Pharmacy.ScalarAsync<Guid>("SELECT consumed_by_document_id FROM identity.manager_overrides WHERE id = @id", ("id", approval))).Should().Be(done.Id);
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(4)], [CardRefund(40)]));
    }

    [Fact] // US-06-23-AC5, TS-06-141
    public async Task Refunds_and_cash_out_never_take_more_than_the_drawer_has()
    {
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        for (var run = 0; run < 4; run++)
        {
            var drawer = await Pharmacy.DrawerAsync();
            var sale = await SoldAsync(drawer, 1, 100);

            var answers = await Task.WhenAll(drawer.ReturnAsync(sale.Id, [sale.Back(8)]), drawer.MoveAsync(manager, "CashOut", 50));

            answers.Select(a => a.Status).Order().Should().Equal(201, 422);
            answers.Single(a => a.Status == 422).Code.Should().BeOneOf("SALES.REFUND_EXCEEDS_CASH_AVAILABLE", "SALES.CASH_OUT_EXCEEDS_AVAILABLE");
            (await drawer.LedgerSumAsync()).Should().BeOneOf(20, 50);
        }
    }

    [Fact] // BR-06-016, BR-06-018: also a mistake in the code cannot change what is decided
    public async Task Decided_returns_and_refunds_cannot_be_changed_in_the_database()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var sale = await SoldAsync(drawer);
        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(5)]));

        foreach (var sql in new[]
        {
            "UPDATE sales.sales_returns SET refund_total = 1 WHERE id = @id", "UPDATE sales.sales_returns SET status = 'Rejected' WHERE id = @id", "DELETE FROM sales.sales_returns WHERE id = @id",
            "UPDATE sales.sales_return_lines SET quantity_base_units = 1 WHERE sales_return_id = @id", "UPDATE sales.refunds SET amount = 1 WHERE sales_return_id = @id", "DELETE FROM sales.refunds WHERE sales_return_id = @id",
            "UPDATE sales.sale_lines SET returned_quantity_base_units = 21 WHERE sale_id = (SELECT sale_id FROM sales.sales_returns WHERE id = @id)",
        })
        {
            await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql, ("id", done.Id))).Should().ThrowAsync<Npgsql.PostgresException>(sql);
        }
    }
}
