using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>What happens to returned items (US-06-24), their effect on costs and reports, and the receipt of a return. Permission and branch checks (US-06-24-AC6, TS-06-148): AuthorizationTests.</summary>
public sealed class ReturnInspectionTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    public override Task InitializeAsync() => Pharmacy.PricesIncludeTaxAsync(false);

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private async Task<DateOnly> TodayAsync() => (await Pharmacy.StockContextAsync()).BusinessDate;

    private Task DirectRestockAsync(bool allowed) => Pharmacy.SetAsync("/api/v1/settings/organization", "AllowDirectRestockOnReturn", allowed);

    /// <summary>10 units of one batch, sold and returned.</summary>
    private async Task<(CashDrawer Drawer, Guid Batch, ApiResponse Return)> ReturnedAsync(DateOnly? expiry = null)
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(0));
        var batch = await Pharmacy.BatchAsync(medicine, 30, expiry ?? (await TodayAsync()).AddDays(100), 6.25m);
        var sale = await drawer.SoldAsync(20, Line(medicine, 2));
        return (drawer, batch, Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)])));
    }

    [Fact] // US-06-24-AC1, TS-06-143
    public async Task The_queue_shows_what_waits_and_for_how_long()
    {
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        var (old, recent, done) = (await ReturnedAsync(), await ReturnedAsync(), await ReturnedAsync());
        await Pharmacy.ExecuteAsync("""
            ALTER TABLE sales.sales_returns DISABLE TRIGGER USER;
            UPDATE sales.sales_returns SET business_date = business_date - 9, completed_at = completed_at - interval '9 days' WHERE id = @old;
            UPDATE sales.sales_returns SET business_date = business_date - 7, completed_at = completed_at - interval '7 days' WHERE id = @recent;
            ALTER TABLE sales.sales_returns ENABLE TRIGGER USER;
            ALTER TABLE sales.cash_movements DISABLE TRIGGER USER;
            UPDATE sales.cash_movements SET business_date = business_date - 9 WHERE source_document_id = @old;
            UPDATE sales.cash_movements SET business_date = business_date - 7 WHERE source_document_id = @recent;
            ALTER TABLE sales.cash_movements ENABLE TRIGGER USER;
            """, ("old", old.Return.Id), ("recent", recent.Return.Id));
        (await manager.InspectAsync(done.Return, "Discarded")).Status.Should().Be(200);

        var queue = await manager.GetAsync(Pharmacy.ReturnUrl("/inspection-queue?pageSize=100"));

        queue.Status.Should().Be(200, queue.Text);
        var items = queue["items"].EnumerateArray().ToList();
        items.Select(i => i.GetProperty("returnId").GetGuid()).Should().NotContain(done.Return.Id).And.ContainInOrder(old.Return.Id, recent.Return.Id);
        var item = items.Single(i => i.GetProperty("returnId").GetGuid() == old.Return.Id);
        var line = old.Return["lines"][0];
        (item.GetProperty("returnNumber").GetString(), item.GetProperty("ageDays").GetInt32(), item.GetProperty("isOverdue").GetBoolean(), item.GetProperty("quantityBaseUnits").GetInt32())
            .Should().Be((old.Return["returnNumber"].GetString(), 9, true, 10));
        foreach (var field in new[] { "medicineNameEn", "batchNumber", "expiryDate" })
        {
            item.GetProperty(field).GetString().Should().Be(line.GetProperty(field).GetString());
        }

        items.Single(i => i.GetProperty("returnId").GetGuid() == recent.Return.Id).GetProperty("isOverdue").GetBoolean().Should().BeFalse("7 days are not more than 7");
    }

    [Fact] // US-06-24-AC2, AC4, TS-06-144, TS-06-146
    public async Task A_restocked_item_is_back_in_its_batch_at_its_cost_once()
    {
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        var (_, batch, done) = await ReturnedAsync();
        var key = CashDrawer.NewKey();

        var restocked = await manager.InspectAsync(done, "Restocked", note: "Sealed", key: key);

        restocked.Status.Should().Be(200, restocked.Text);
        var line = restocked["lines"][0];
        (line.GetProperty("disposition").GetString(), line.GetProperty("dispositionByUserId").GetGuid(), line.GetProperty("dispositionNote").GetString()).Should().Be(("Restocked", manager.Id, "Sealed"));
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(20);
        (await Pharmacy.ScalarAsync<string>("SELECT type || ' ' || quantity_delta || ' ' || unit_cost FROM inventory.stock_movements WHERE source_document_id = @id", ("id", done.Id))).Should().Be("SalesReturn 10 6.2500");
        (await Pharmacy.AuditCountAsync("SALES.RETURN_DISPOSITION_SET", line.GetProperty("id").GetGuid())).Should().Be(1);

        (await manager.InspectAsync(done, "Restocked", note: "Sealed", key: key)).Text.Should().Be(restocked.Text);
        await Pharmacy.RefusedAsync(409, "SALES.DISPOSITION_ALREADY_SET", () => manager.InspectAsync(done, "Discarded"));
        (await manager.InspectAsync(done, "PendingInspection")).FieldError("disposition").Should().Be("COMMON.VALUE_INVALID");
        (await manager.PostAsync(Pharmacy.ReturnUrl($"/{done.Id}/lines/{Guid.NewGuid()}/disposition"), new { disposition = "Discarded" }, key: CashDrawer.NewKey())).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-06-24 (user story), SPEC-01 §5.3; US-04-08-AC1: the stock card names the return
    public async Task A_pharmacist_restocks_an_item_and_the_stock_card_shows_the_return()
    {
        var pharmacist = await Pharmacy.UserAsync(SystemRoles.Pharmacist);
        var (_, batch, done) = await ReturnedAsync();
        (await pharmacist.GetAsync(Pharmacy.ReturnUrl("/inspection-queue?pageSize=100"))).Text.Should().Contain(done.Id.ToString());

        var restocked = await pharmacist.InspectAsync(done, "Restocked");

        restocked.Status.Should().Be(200, restocked.Text);
        restocked["lines"][0].GetProperty("dispositionByUserId").GetGuid().Should().Be(pharmacist.Id);
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(20);
        var card = await Pharmacy.Owner.GetAsync($"{Url}/medicines/{done["lines"][0].GetProperty("medicineId").GetGuid()}/stock-card");
        card.Status.Should().Be(200, card.Text);
        var movement = card["items"].EnumerateArray().Single(m => m.GetProperty("type").GetString() == "SalesReturn");
        (movement.GetProperty("sourceDocumentId").GetGuid(), movement.GetProperty("sourceDocumentNumber").GetString()).Should().Be((done.Id, done["returnNumber"].GetString()));
    }

    [Fact] // US-06-24 edge case, TS-06-146
    public async Task Simultaneous_inspections_decide_once()
    {
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        for (var run = 0; run < 4; run++)
        {
            var (_, batch, done) = await ReturnedAsync();

            var answers = await Task.WhenAll(manager.InspectAsync(done, "Restocked"), Pharmacy.Owner.InspectAsync(done, "Discarded"), Pharmacy.Owner.InspectAsync(done, "Restocked"));

            answers.Select(a => a.Status).Order().Should().Equal(200, 409, 409);
            var winner = answers.Single(a => a.Status == 200)["lines"][0].GetProperty("disposition").GetString();
            (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(winner == "Restocked" ? 20 : 10);
        }
    }

    [Fact] // US-06-24-AC3, TS-06-145 (CS-02), SPEC-06 §13 case 12
    public async Task What_may_not_be_sold_can_only_be_discarded()
    {
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        var today = await TodayAsync();
        foreach (var (change, reason) in new[] { ("expiry_date = @today, status = 'Expired'", "Expired"), ("expiry_date = @today + 30", "DoNotSellWindow"), ("quarantined_at = now(), quarantine_reason = 'Recall', status = 'Quarantined'", "Quarantined") })
        {
            var (_, batch, done) = await ReturnedAsync();
            await Pharmacy.ExecuteAsync($"UPDATE inventory.batches SET {change} WHERE id = @b AND @today::date IS NOT NULL", ("b", batch), ("today", today));
            await Pharmacy.SetAsync($"/api/v1/branches/{Pharmacy.BranchId}/settings", "DoNotSellWindowDays", 30);

            (await Pharmacy.RefusedAsync(422, "SALES.RESTOCK_NOT_ALLOWED", () => manager.InspectAsync(done, "Restocked")))["reason"].GetString().Should().Be(reason);
            (await manager.InspectAsync(done, "Discarded"))["lines"][0].GetProperty("disposition").GetString().Should().Be("Discarded");

            (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(10);
            await Pharmacy.SetAsync($"/api/v1/branches/{Pharmacy.BranchId}/settings", "DoNotSellWindowDays", 0);
        }
    }

    [Fact] // US-06-24-AC5, TS-06-147, VR-06-038
    public async Task An_item_is_inspected_at_the_return_only_when_the_pharmacy_allows_it()
    {
        var (manager, cashier, medicine) = (await Pharmacy.DrawerAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(0));
        var batch = await Pharmacy.BatchAsync(medicine, 30, (await TodayAsync()).AddDays(100));
        var sale = await manager.SoldAsync(20, Line(medicine, 2));
        (await Pharmacy.RefusedAsync(400, "COMMON.VALIDATION_FAILED", () => manager.ReturnAsync(sale.Id, [sale.Back(5, disposition: "Restocked")]))).FieldError("lines[0].disposition").Should().Be("COMMON.VALUE_INVALID");

        await DirectRestockAsync(true);
        await Pharmacy.RefusedAsync(403, "IDENTITY.PERMISSION_DENIED", () => cashier.ReturnAsync(sale.Id, [sale.Back(5, disposition: "Restocked")]));
        var done = Completed(await manager.ReturnAsync(sale.Id, [sale.Back(5, disposition: "Restocked")]));
        done["lines"][0].GetProperty("disposition").GetString().Should().Be("Restocked");
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(15);

        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET quarantined_at = now(), quarantine_reason = 'Recall', status = 'Quarantined' WHERE id = @b", ("b", batch));
        await Pharmacy.RefusedAsync(422, "SALES.RESTOCK_NOT_ALLOWED", () => manager.ReturnAsync(sale.Id, [sale.Back(5, disposition: "Restocked")]));
        Completed(await manager.ReturnAsync(sale.Id, [sale.Back(5, disposition: "Discarded")]))["lines"][0].GetProperty("disposition").GetString().Should().Be("Discarded");
        await DirectRestockAsync(false);
    }

    [Fact] // US-06-24 edge case: also when the cashier already said what should happen to the item
    public async Task Items_of_a_waiting_return_are_not_inspected()
    {
        await DirectRestockAsync(true);
        var (creator, other) = (await Pharmacy.DrawerAsync(SystemRoles.Manager), await Pharmacy.UserAsync(SystemRoles.Manager));
        var sale = await creator.SoldAsync(1200, Line(await Pharmacy.InStockAsync(10, packPrice: 1200)));
        var waiting = Completed(await creator.ReturnAsync(sale.Id, [sale.Back(10, disposition: "Restocked")]));

        waiting["lines"][0].GetProperty("disposition").GetString().Should().Be("PendingInspection");
        (await other.GetAsync(Pharmacy.ReturnUrl("/inspection-queue?pageSize=100"))).Text.Should().NotContain(waiting.Id.ToString());
        await Pharmacy.RefusedAsync(409, "SALES.RETURN_NOT_COMPLETED", () => other.InspectAsync(waiting, "Discarded"));
        await Pharmacy.RefusedAsync(409, "SALES.RETURN_NOT_COMPLETED", () => other.PostAsync(Pharmacy.ReturnUrl($"/{waiting.Id}/prints"), new { }, key: CashDrawer.NewKey()));
        await DirectRestockAsync(false);
    }

    [Fact] // CS-10 for the inspection
    public async Task A_failure_at_any_write_leaves_the_item_waiting()
    {
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        var (_, _, done) = await ReturnedAsync();
        var key = CashDrawer.NewKey();

        await Pharmacy.AssertNoTraceAsync(
            ["platform.idempotency_records", "inventory.stock_movements", "inventory.batch_balances", "sales.sale_line_allocations", "sales.sales_return_lines", "platform.audit_logs"], async () =>
            {
                var failed = await manager.InspectAsync(done, "Restocked", key: key);
                failed.Status.Should().Be(500, failed.Text);
                throw new InvalidOperationException(failed.Code);
            });

        (await manager.InspectAsync(done, "Restocked", key: key)).Status.Should().Be(200);
    }

    [Fact] // US-06-19-AC3, TS-06-112, BR-06-032: 10 units back from B1, 5 units of B2 lost
    public async Task Only_restocked_items_reduce_the_cost_of_goods()
    {
        var (manager, drawer, medicine, today) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(0), await TodayAsync());
        var (b1, b2) = (await Pharmacy.BatchAsync(medicine, 12, today.AddDays(100), 6.25m), await Pharmacy.BatchAsync(medicine, 50, today.AddDays(200), 6.5m));
        var sale = await drawer.SoldAsync(20, Line(medicine, 2));
        Guid Allocation(Guid batch) => sale["lines"][0].GetProperty("batches").EnumerateArray().Single(b => b.GetProperty("batchId").GetGuid() == batch).GetProperty("id").GetGuid();
        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10, allocationId: Allocation(b1)), sale.Back(5, allocationId: Allocation(b2))]));
        (await CostsAsync()).Should().Be((127, 127, 0), "nothing was inspected yet");

        await manager.InspectAsync(done, "Restocked");
        await manager.InspectAsync(done, "Discarded", 1);

        (await CostsAsync()).Should().Be((127, 64.5m, 32.5m));
        var plain = await drawer.User.GetAsync(Pharmacy.Url($"/{sale.Id}"));
        var ownReturn = await drawer.User.GetAsync(Pharmacy.ReturnUrl($"/{done.Id}"));
        (plain.Text + ownReturn.Text + done.Text).Should().NotContainAny("netCogs", "returnLoss", "unitCost", "costAmount");
        (await manager.GetAsync(Pharmacy.ReturnUrl($"/{done.Id}")))["lines"][0].GetProperty("costAmount").GetDecimal().Should().Be(62.5m);

        async Task<(decimal, decimal, decimal)> CostsAsync()
        {
            var line = (await manager.GetAsync(Pharmacy.Url($"/{sale.Id}")))["lines"][0];
            return (line.GetProperty("cogs").GetDecimal(), line.GetProperty("netCogs").GetDecimal(), line.GetProperty("returnLoss").GetDecimal());
        }
    }

    [Fact] // US-06-10-AC5, TS-06-056, FR-06-025: a return belongs to the session that paid it
    public async Task The_report_of_a_session_shows_its_returns()
    {
        var (manager, seller, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync());
        var taxed = await Pharmacy.InStockAsync(100, taxCategoryId: await Pharmacy.TaxAsync(14));
        var sale = Completed(await seller.SellAsync(22.8m, [Line(taxed, 2)], [Card(12.8m), Cash(10)]));
        await drawer.SoldAsync(34.2m, Line(taxed, 3));
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)], [CashRefund(10), CardRefund(1.4m)]));

        var report = await manager.GetAsync($"{drawer.Url}/report");

        (report["cashSales"].GetDecimal(), report["cashRefunds"].GetDecimal(), report["expectedCash"].GetDecimal()).Should().Be((34.2m, 10, 24.2m));
        var sales = report["sales"];
        string[] figures = ["saleCount", "netAmount", "taxAmount", "totalAmount", "returnCount", "returnNetAmount", "returnTaxAmount", "returnTotalAmount", "netSalesAmount"];
        figures.Select(f => sales.GetProperty(f).GetDecimal()).Should().Equal(1, 30, 4.2m, 34.2m, 1, 10, 1.4m, 11.4m, 20);
        sales.GetProperty("payments").EnumerateArray().Select(p => (p.GetProperty("method").GetString(), p.GetProperty("received").GetDecimal(), p.GetProperty("refunded").GetDecimal())).Should().Equal(("Cash", 34.2m, 10), ("Card", 0, 1.4m));
        sales.GetProperty("taxes").EnumerateArray().Should().ContainSingle().Which.GetProperty("returnedTaxAmount").GetDecimal().Should().Be(1.4m);
        (await manager.GetAsync($"{seller.Url}/report"))["sales"].GetProperty("returnCount").GetInt32().Should().Be(0);
    }

    [Fact] // SPEC-06 §8.6 and §10: the receipt of a return
    public async Task A_return_is_printed_with_its_refunds_and_the_original_invoice()
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(20));
        var sale = Completed(await drawer.SellAsync(20, [Line(medicine, 2)], [Card(20)]));
        var done = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)], [CardRefund(10, "REF0A1B2C3D4")]));
        Task<ApiResponse> Print(object? input = null) => drawer.User.PostAsync(Pharmacy.ReturnUrl($"/{done.Id}/prints"), input ?? new { }, key: CashDrawer.NewKey());

        var original = await Print();

        original.Status.Should().Be(201, original.Text);
        (original["copyNumber"].GetInt32(), original["isCopy"].GetBoolean(), original["format"].GetString()).Should().Be((0, false, "Thermal80mm"));
        original["seller"].GetProperty("branchNameAr").GetString().Should().Be("الفرع الرئيسي");
        var printed = original["return"];
        (printed.GetProperty("returnNumber").GetString(), printed.GetProperty("invoiceNumber").GetString()).Should().Be((done["returnNumber"].GetString(), sale["invoiceNumber"].GetString()));
        printed.GetProperty("refunds")[0].GetProperty("terminalReference").GetString().Should().Be("C3D4");

        var copies = await Task.WhenAll(Print(new { format = "A4", language = "en" }), Print(), Print());
        copies.Select(c => (c["copyNumber"].GetInt32(), c["isCopy"].GetBoolean())).Order().Should().Equal((1, true), (2, true), (3, true));
        (await Pharmacy.AuditCountAsync("SALES.RECEIPT_REPRINTED", done.Id)).Should().Be(3);
        (await Print(new { format = "A5" })).FieldError("format").Should().Be("COMMON.VALUE_INVALID");
    }

    [Fact] // SPEC-06 §8.6
    public async Task The_invoice_shows_only_the_end_of_the_reference_of_a_card_refund()
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(20));
        var sale = Completed(await drawer.SellAsync(20, [Line(medicine, 2)], [Card(20)]));
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)], [CardRefund(10, "REF0A1B2C3D4")]));

        var receipt = await drawer.User.PostAsync(Pharmacy.Url($"/{sale.Id}/prints"), new { }, key: CashDrawer.NewKey());

        receipt.Status.Should().Be(201, receipt.Text);
        receipt["sale"].GetProperty("returns")[0].GetProperty("refunds")[0].GetProperty("terminalReference").GetString().Should().Be("C3D4");
    }

    [Fact] // SPEC-06 §10
    public async Task The_list_of_returns_is_filtered()
    {
        var (_, _, done) = await ReturnedAsync();
        var sale = done["saleId"].GetGuid();

        (await IdsAsync($"?saleId={sale}")).Should().Equal(done.Id);
        (await IdsAsync($"?saleId={sale}&status=Completed&from={done["businessDate"].GetString()}")).Should().Equal(done.Id);
        (await IdsAsync($"?saleId={sale}&status=Rejected")).Should().BeEmpty();
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl("?status=Open"))).FieldError("status").Should().NotBeNull();
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl("?from=2020-01-01"))).FieldError("from").Should().NotBeNull();
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl($"/{Guid.NewGuid()}"))).Code.Should().Be("COMMON.NOT_FOUND");

        async Task<Guid[]> IdsAsync(string query) => [.. (await Pharmacy.Owner.GetAsync(Pharmacy.ReturnUrl(query)))["items"].EnumerateArray().Select(r => r.GetProperty("id").GetGuid())];
    }
}
