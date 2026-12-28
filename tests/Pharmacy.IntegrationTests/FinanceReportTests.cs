using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The reports of V1.4 with the worked example of SPEC-09 §6.3; every number was calculated by hand there. The tests only read.</summary>
public sealed class ReferenceDayReportTests(ReferenceDay day) : IClassFixture<ReferenceDay>, IAsyncLifetime
{
    private const string Day = "from=2026-11-09&to=2026-11-09";
    private static readonly string[] Sales = ["quantitySold", "saleCount", "grossSales", "discounts", "salesReturns", "netSales", "share"];

    public Task InitializeAsync()
    {
        day.Pharmacy.SetClock("2026-11-10T10:00:00");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => InitializeAsync();

    [Fact] // US-09-04-AC1, TS-09-024
    public async Task Sales_by_medicine_and_category()
    {
        var report = await day.Manager.ReportAsync("sales/analysis?groupBy=medicine&" + Day);
        report.Items().Select(r => r.GetProperty("medicine").GetProperty("id").GetGuid()).Should().Equal(day.A, day.B);
        report.Items()[0].Numbers(Sales).Should().Equal(10, 1, 500, 20, 100, 380, 79.17m);
        report.Items()[0].GetProperty("quantityPacks").GetDecimal().Should().Be(10);
        report.Items()[1].Numbers(Sales).Should().Equal(4, 1, 100, 0, 0, 100, 20.83m);
        report["totals"].Numbers(Sales).Should().Equal(14, 2, 600, 20, 100, 480, 100);

        var byCategory = await day.Manager.ReportAsync("sales/analysis?groupBy=category&" + Day);
        byCategory["totals"].Numbers(Sales).Should().Equal(14, 2, 600, 20, 100, 480, 100);
        byCategory.Items().Sum(r => r.GetProperty("netSales").GetDecimal()).Should().Be(480);
    }

    [Fact] // US-09-04-AC2, TS-09-025, FR-09-014
    public async Task Sales_by_payment_method_are_the_cash_flow_from_sales()
    {
        var report = await day.Manager.ReportAsync("sales/analysis?groupBy=paymentMethod&" + Day);
        report.Items().Select(r => r.GetProperty("method").GetString()).Should().Equal("Cash", "Card");
        report.Items()[0].Numbers("received", "refunded", "net").Should().Equal(480, 100, 380);
        report.Items()[1].Numbers("received", "refunded", "net").Should().Equal(114, 0, 114);
        report["totals"].Numbers("received", "refunded", "net").Should().Equal(594, 100, 494);
    }

    [Fact] // US-09-06-AC1, TS-09-039
    public async Task Returns_with_the_original_sale_and_the_return_rate()
    {
        var report = await day.Manager.ReportAsync("sales/returns?" + Day);
        var row = report.Items().Should().ContainSingle().Subject;
        var back = row.GetProperty("return");
        (back.GetProperty("saleBusinessDate").GetString(), back.GetProperty("businessDate").GetString(), back.GetProperty("approvedByName").ValueKind).Should().Be(("2026-11-08", "2026-11-09", JsonValueKind.Null));
        row.Numbers("quantity", "returnAmount", "taxReversed", "cashRefunded", "cardRefunded", "restocked", "discarded", "pendingInspection").Should().Equal(2, 100, 0, 100, 0, 100, 0, 0);
        report["totals"].Numbers("returnAmount", "returnRatePct").Should().Equal(100, 17.24m); // 100 of 580
        report.Text.Should().NotContain("ost\"", "a report of sales shows no cost");
    }

    [Fact] // US-09-17-AC1, TS-09-091, FR-09-039, BR-09-017
    public async Task Tax_by_rate()
    {
        var report = await day.Manager.ReportAsync("tax-summary?" + Day);
        string[] fields = ["ratePercent", "netSales", "returnedNet", "taxableBase", "taxOnSales", "taxReversed", "netTaxCollected"];
        report.Items().Select(r => r.Numbers(fields)).Should().BeEquivalentTo(new decimal?[][] { [14, 100, 0, 100, 14, 0, 14], [0, 480, 100, 380, 0, 0, 0] }, o => o.WithStrictOrdering());
        report["totals"].Numbers([.. fields[1..], "inputTaxTotal"]).Should().Equal(580, 100, 480, 14, 0, 14, 0);
        (await day.Manager.CsvAsync("tax-summary?format=csv&" + Day))[^1][0].Should().Be("For information only. This report is not a tax return.");
    }

    [Fact] // US-09-12-AC1, TS-09-071, FR-09-030
    public async Task Purchases_in_every_group()
    {
        foreach (var group in new[] { "supplier", "medicine", "category", "day" })
        {
            var report = await day.Manager.ReportAsync($"purchases?groupBy={group}&{Day}");
            report.Items().Should().ContainSingle().Which.Numbers("receivedQuantity", "receipts", "reversals", "supplierReturns", "netPurchases").Should().Equal(20, 240, 0, 0, 240);
            report["totals"].Numbers("receipts", "netPurchases").Should().Equal(240, 240);
        }
    }

    [Fact] // US-09-11-AC1, TS-09-067, FR-09-029
    public async Task Losses()
    {
        var report = await day.Manager.ReportAsync("inventory/losses?" + Day);
        var row = report.Items().Should().ContainSingle().Subject;
        row.GetProperty("type").GetString().Should().Be("WriteOffDamaged");
        row.Numbers("quantity", "costValue").Should().Equal(1, 35);
        row.GetProperty("loss").GetProperty("documentNumber").GetString().Should().NotBeNullOrEmpty();
        report["totals"].Numbers("quantity", "costValue").Should().Equal(1, 35);
        report["totals"].GetProperty("types").EnumerateArray().Select(t => t.GetProperty("costValue").GetDecimal()).Should().Equal(35, 0, 0, 0);
    }

    [Fact] // US-09-09-AC1, TS-09-059, FR-09-025, FR-09-026, RC-04, SAC-09-08
    public async Task The_stock_of_the_past_and_how_its_value_changed()
    {
        async Task<decimal> AsOfAsync(string date) => (await day.Manager.ReportAsync("inventory/valuation?asOf=" + date))["totals"].GetProperty("value").GetDecimal();
        (await AsOfAsync("2026-11-08")).Should().Be(day.OpeningValuation);
        (await AsOfAsync("2026-11-09")).Should().Be(day.OpeningValuation - 135).And.Be(await day.ValuationAsync());
        (await AsOfAsync("2026-10-01")).Should().Be(0, "the batches did not exist (SPEC-09 §13 case 10)");

        var report = await day.Manager.ReportAsync("inventory/roll-forward?" + Day);
        report.Items().Select(r => (r.GetProperty("line").GetString(), r.GetProperty("value").GetDecimal())).Should().Equal(
            ("Opening", day.OpeningValuation), ("Receipt", 240), ("Sale", -445), ("SaleVoid", 35), ("SalesReturn", 70), ("WriteOffDamaged", -35), ("Closing", day.OpeningValuation - 135));
        report["totals"].Numbers("openingValue", "change", "closingValue").Should().Equal(day.OpeningValuation, -135, day.OpeningValuation - 135);
    }

    [Fact] // US-09-21-AC1, TS-09-107, FR-09-048, SAC-09-01
    public async Task Operating_summary_of_a_branch_and_of_all()
    {
        decimal[] expected = [480, 340, 140, 150, 35, 0, 0, -45, 494, 1000, -656];
        var report = await day.Manager.ReportAsync("operating-summary?" + Day);
        report.Items().Select(r => r.GetProperty("amount").GetDecimal()).Should().Equal(expected);
        report.Items().Select(r => r.GetProperty("line").GetString()).Should().StartWith("netSales").And.EndWith("netCashFlow");
        report["totals"].Numbers("contributionAfterExpenses", "netCashFlow").Should().Equal(-45, -656);
        (await day.Manager.CsvAsync("operating-summary?format=csv&lang=ar&" + Day))[^1][0].Should().Be("معلومات للإدارة، وليست صافي الربح.");

        var all = await day.Pharmacy.Owner.GetAsync("/api/v1/reports/operating-summary?" + Day);
        all.Items().Select(r => r.GetProperty("amount").GetDecimal()).Should().Equal(expected);
        all["meta"].GetProperty("branchId").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact] // US-09-21-AC1, FR-09-047, RC-09
    public async Task Branches_side_by_side()
    {
        string[] fields = ["netSales", "saleCount", "averageBasket", "grossProfit", "grossMarginPct", "expenses", "writeOffLoss", "contributionAfterExpenses", "closingInventoryValue", "nearExpiryValue", "cashVarianceTotal", "share"];
        var report = await day.Pharmacy.Owner.GetAsync("/api/v1/reports/branch-comparison?sort=-netSales&" + Day);
        report.Status.Should().Be(200, report.Text);
        report.Items().Select(r => r.GetProperty("branch").GetProperty("code").GetString()).Should().Equal("CAI01", "ALX02");
        report.Items()[0].Numbers(fields).Should().Equal(480, 2, 290, 140, 29.17m, 150, 35, -45, day.OpeningValuation - 135, 0, -5, 100);
        report.Items()[1].Numbers(fields).Should().Equal(0, 0, null, 0, null, 0, 0, 0, 0, 0, 0, 0);
        report["totals"].Numbers(fields).Should().Equal(report.Items()[0].Numbers(fields));
    }

    [Fact] // US-09-20-AC1, TS-09-103, FR-09-046
    public async Task Dashboard_of_the_day()
    {
        day.Pharmacy.SetClock("2026-11-09T20:00:00");
        var dashboard = await day.Pharmacy.Owner.GetAsync($"/api/v1/branches/{day.Pharmacy.BranchId}/dashboard");
        dashboard.Status.Should().Be(200, dashboard.Text);
        dashboard["businessDate"].GetString().Should().Be("2026-11-09");
        dashboard["sales"].Numbers("netSales", "saleCount", "averageBasket").Should().Equal(480, 2, 290);
        dashboard["sales"].GetProperty("trend").EnumerateArray().Select(t => t.GetProperty("netSales").GetDecimal()).Should().HaveCount(14).And.EndWith([0, 100, 480]);
        dashboard["profit"].Numbers("grossProfit", "grossMarginPct").Should().Equal(140, 29.17m);
        dashboard["expiry"].Numbers("expired", "nearExpiry").Should().Equal(0, 0);
        dashboard["openCash"].Numbers("sessionCount", "cash").Should().Equal(1, 100); // the drawer of yesterday
        var all = await day.Pharmacy.Owner.GetAsync("/api/v1/dashboard");
        all["sales"].GetProperty("netSales").GetDecimal().Should().Be(480);
        all["branchId"].ValueKind.Should().Be(JsonValueKind.Null);
    }
}

/// <summary>What the worked example does not have: several cashiers and hours, inspections, approvals, returns to suppliers, stocktakes, and who may read what.</summary>
public sealed class FinanceReportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private static readonly string[] Tiles = ["sales", "profit", "lowStock", "expiry", "openCash"];

    public Task InitializeAsync() => pharmacy.PricesIncludeTaxAsync(false);

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private async Task<(Guid Medicine, Guid Batch)> MedicineAsync(decimal price, decimal cost, decimal tax = 0, int units = 500, string expires = "2029-01-01")
    {
        var medicine = (await pharmacy.MedicineAsync(new { tradeNameEn = CatalogData.Unique("Medicine"), packSize = 1, price = new { packPrice = price }, prescriptionClass = "OTC", taxCategoryId = await pharmacy.TaxAsync(tax) })).Id;
        return (medicine, await pharmacy.BatchAsync(medicine, units, Date(expires), cost));
    }

    [Fact] // US-09-04-AC3, AC4, TS-09-026, TS-09-027
    public async Task Sales_by_cashier_and_hour()
    {
        var (c1, c2) = (await pharmacy.DrawerAsync(), await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Cashier), 500));
        await pharmacy.ExecuteAsync("UPDATE identity.users SET full_name = 'Zaki' WHERE id = @u", ("u", c2.User.Id));
        pharmacy.SetClock("2026-06-10T07:00:00");
        var (a, _) = await MedicineAsync(50, 35);
        pharmacy.SetClock("2026-06-10T07:15:00"); // 10:15 in Cairo, in summer time
        var sale = await c1.SoldAsync(500, Line(a, 10));
        Completed(await c2.ReturnAsync(sale.Id, [sale.Back(2)]));
        pharmacy.SetClock("2026-06-10T20:30:00"); // 23:30
        await c2.SoldAsync(100, Line(a, 2));
        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", c1.User.Id));

        var byCashier = (await pharmacy.Owner.ReportAsync("sales/analysis?groupBy=cashier&preset=Today")).Items().ToDictionary(r => r.GetProperty("cashier").GetProperty("id").GetGuid());
        byCashier.Should().HaveCount(2);
        byCashier[c1.User.Id].Numbers("saleCount", "grossSales", "salesReturns", "netSales").Should().Equal([1, 500, 0, 500], "somebody who has left is still listed");
        byCashier[c2.User.Id].Numbers("saleCount", "grossSales", "salesReturns", "netSales").Should().Equal([1, 100, 100, 0], "a return belongs to whoever paid it");

        var byHour = (await pharmacy.Owner.ReportAsync("sales/analysis?groupBy=hourOfDay&preset=Today&pageSize=100")).Items();
        byHour.Select(r => r.GetProperty("hour").GetInt32()).Should().Equal(Enumerable.Range(0, 24));
        byHour[10].Numbers("saleCount", "netSales").Should().Equal(1, 400);
        byHour[23].Numbers("saleCount", "netSales").Should().Equal(1, 100);
        byHour.Sum(r => r.GetProperty("netSales").GetDecimal()).Should().Be(500);
    }

    [Fact] // US-09-06-AC2, AC3, TS-09-040, TS-09-041; US-09-11-AC1 and US-09-17-AC1 with 10 units of 12.50
    public async Task Returns_by_what_became_of_the_goods()
    {
        var (cashier, manager) = (await pharmacy.DrawerAsync(), await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Manager), 5000));
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        pharmacy.SetClock("2026-07-01T08:00:00");
        var ((a, _), (b, _)) = (await MedicineAsync(50, 12.5m), await MedicineAsync(25, 15, tax: 14));
        pharmacy.SetClock("2026-07-02T10:00:00");
        var sale = await cashier.SoldAsync(3057, Line(a, 60), Line(b, 2));
        var r2 = Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(1), sale.Back(2, 1)])); // 1 x A waits for the inspection
        Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(10)]));
        var waiting = Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(20)]));
        var rejected = Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(20)]));
        (waiting["status"].GetString(), rejected["status"].GetString()).Should().Be(("PendingApproval", "PendingApproval"));
        (await manager.User.RejectAsync(rejected.Id)).Status.Should().BeInRange(200, 204);
        var lines = r2["lines"].EnumerateArray().ToList();
        var ofB = lines.Single(l => l.GetProperty("quantityBaseUnits").GetInt32() == 2).GetProperty("id").GetGuid();
        (await pharmacist.PostAsync($"{pharmacy.ReturnUrl()}/{r2.Id}/lines/{ofB}/disposition", new { disposition = "Restocked" }, key: CashDrawer.NewKey())).Status.Should().Be(200);
        var second = await pharmacy.ScalarAsync<Guid>("SELECT l.id FROM sales.sales_return_lines l JOIN sales.sales_returns r ON r.id = l.sales_return_id WHERE r.sale_id = @s AND l.quantity_base_units = 10", ("s", sale.Id));
        var secondReturn = await pharmacy.ScalarAsync<Guid>("SELECT sales_return_id FROM sales.sales_return_lines WHERE id = @l", ("l", second));
        (await pharmacist.PostAsync($"{pharmacy.ReturnUrl()}/{secondReturn}/lines/{second}/disposition", new { disposition = "Discarded", note = "Opened packs" }, key: CashDrawer.NewKey())).Status.Should().Be(200);

        var report = await pharmacy.Owner.ReportAsync("sales/returns?preset=Today");
        report.Items().Should().HaveCount(2, "one waits for an approval and one was rejected");
        report["totals"].Numbers("returnAmount", "taxReversed", "cashRefunded", "pendingInspection", "restocked", "discarded", "returnRatePct").Should().Equal(600, 7, 607, 50, 50, 500, 19.67m); // of 3,050
        (await pharmacy.Owner.ReportAsync("sales/returns?preset=Today&disposition=Discarded"))["totals"].Numbers("returnAmount", "discarded").Should().Equal(500, 500);
        (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl("sales/returns?preset=Today&disposition=Lost"))).FieldError("disposition").Should().Be("COMMON.VALUE_INVALID");

        var losses = await pharmacy.Owner.ReportAsync("inventory/losses?preset=Today&type=DiscardedReturn");
        losses.Items().Should().ContainSingle().Which.Numbers("quantity", "costValue").Should().Equal(10, 125);
        (await pharmacy.Owner.ReportAsync("operating-summary?preset=Today")).Items().Single(r => r.GetProperty("line").GetString() == "returnLoss").GetProperty("amount").GetDecimal().Should().Be(125);
        (await pharmacy.Owner.ReportAsync("tax-summary?preset=Today")).Items().Single(r => r.GetProperty("ratePercent").GetDecimal() == 14).Numbers("netSales", "returnedNet", "taxOnSales", "taxReversed").Should().Equal(50, 50, 7, 7);

        (await manager.ApproveAsync(waiting.Id)).Status.Should().Be(200);
        (await pharmacy.Owner.ReportAsync("sales/returns?preset=Today&sort=-returnAmount")).Items()[0].GetProperty("return").GetProperty("approvedByName").GetString().Should().Be("Test MANAGER");
    }

    [Fact] // US-09-12-AC1 (10 x 12.50 = 125.00), US-09-09-AC1, US-09-11-AC1, US-09-17-AC1 (input tax)
    public async Task Goods_from_the_receipt_to_the_write_off()
    {
        var supplier = await pharmacy.SupplierAsync();
        pharmacy.SetClock("2026-08-10T10:00:00");
        var medicine = (await pharmacy.MedicineAsync(new { packSize = 1, price = new { packPrice = 20 }, prescriptionClass = "OTC", taxCategoryId = await pharmacy.TaxAsync(14) })).Id;
        var branch = $"/api/v1/branches/{pharmacy.BranchId}";
        async Task<ApiResponse> ReceiveAsync(string batch)
        {
            var draft = Completed(await pharmacy.Owner.PostAsync($"{branch}/goods-receipts", new
            {
                supplierId = supplier, supplierDeliveryDate = "2026-08-10", lines = new[] { new { medicineId = medicine, batchNumber = batch, expiryDate = "2029-01-01", paidPacks = 10, bonusPacks = 0, unitCostPerPack = 12.5m, discountPercent = 0m } },
            }, key: CashDrawer.NewKey()));
            (await pharmacy.Owner.PostAsync($"{branch}/goods-receipts/{draft.Id}/post", key: CashDrawer.NewKey())).Status.Should().Be(200);
            return await pharmacy.Owner.GetAsync($"{branch}/goods-receipts/{draft.Id}");
        }

        var (first, wrong) = (await ReceiveAsync("FIRST"), await ReceiveAsync("WRONG"));
        var invoice = Completed(await pharmacy.Owner.PostAsync($"{branch}/supplier-invoices", new
        {
            supplierId = supplier, supplierInvoiceNumber = CatalogData.Unique("INV"), invoiceDate = "2026-08-10", supplierStatedTotal = 142.5m,
            lines = new[] { new { goodsReceiptLineId = first["lines"][0].GetProperty("id").GetGuid(), invoicedPacks = 10, unitCostPerPack = 12.5m } },
        }, key: CashDrawer.NewKey()));
        (await pharmacy.Owner.PostAsync($"{branch}/supplier-invoices/{invoice.Id}/post", new { }, key: CashDrawer.NewKey())).Status.Should().Be(200);
        pharmacy.SetClock("2026-08-11T10:00:00");
        (await pharmacy.Owner.PostAsync($"{branch}/goods-receipts/{wrong.Id}/reverse", new { reason = "Delivered to the wrong pharmacy" }, key: CashDrawer.NewKey())).Status.Should().Be(200);
        var back = Completed(await pharmacy.Owner.PostAsync($"{branch}/supplier-returns", new { supplierId = supplier, reasonCode = "Damaged", lines = new[] { new { medicineId = medicine, quantity = 4 } } }, key: CashDrawer.NewKey()));
        (await pharmacy.Owner.PostAsync($"{branch}/supplier-returns/{back.Id}/post", key: CashDrawer.NewKey())).Status.Should().Be(200);

        var purchases = await pharmacy.Owner.ReportAsync("purchases?groupBy=day&from=2026-08-10&to=2026-08-11");
        string[] amounts = ["receipts", "reversals", "supplierReturns", "netPurchases"];
        purchases.Items()[0].Numbers(amounts).Should().Equal(250, 0, 0, 250);
        purchases.Items()[1].Numbers(amounts).Should().Equal(0, 125, 50, -175);
        purchases["totals"].Numbers(amounts).Should().Equal(250, 125, 50, 75);
        var ledger = await pharmacy.ScalarAsync<decimal>("SELECT sum(round(quantity_delta * unit_cost, 2)) FROM inventory.stock_movements WHERE type IN ('Receipt', 'ReceiptReversal', 'SupplierReturn') AND business_date BETWEEN '2026-08-10' AND '2026-08-11'");
        ledger.Should().Be(75, "the purchases are what the stock ledger says");
        (await pharmacy.Owner.ReportAsync("tax-summary?from=2026-08-10&to=2026-08-11"))["totals"].GetProperty("inputTax").EnumerateArray().Single().Numbers("ratePercent", "net", "tax").Should().Equal(14, 125, 17.5m);

        async Task<decimal?[]> ValueAsync(string query) => (await pharmacy.Owner.ReportAsync("inventory/valuation?groupBy=medicine&" + query)).Items().Where(r => r.GetProperty("medicine").GetProperty("id").GetGuid() == medicine).SelectMany(r => r.Numbers("onHand", "value")).ToArray();
        (await ValueAsync("asOf=2026-08-10")).Should().Equal(20, 250);
        (await ValueAsync("asOf=2026-08-11")).Should().Equal(6, 75);
        (await ValueAsync("asOf=2026-08-09")).Should().BeEmpty();
        (await pharmacy.Owner.ReportAsync("inventory/valuation?asOf=2026-08-10"))["meta"].GetProperty("asOf").GetString().Should().Be("2026-08-10");

        // A stocktake that finds two units less and one more; the workflow is US-04-23, the ledger already knows how to be read.
        var batch = await pharmacy.ScalarAsync<Guid>("SELECT id FROM inventory.batches WHERE medicine_id = @m AND batch_number = 'FIRST'", ("m", medicine));
        foreach (var (delta, sequence) in new[] { (-2, 101L), (1, 102L) })
        {
            await pharmacy.ExecuteAsync("""
                INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost, source_document_type, source_document_id, occurred_at, business_date, user_id, correlation_id)
                VALUES (gen_random_uuid(), @o, @b, @m, @batch, @s, 'StocktakeVariance', @d, 5, 12.5, 'Stocktake', gen_random_uuid(), '2026-08-12T10:00:00Z', '2026-08-12', @u, 'test')
                """, ("o", pharmacy.OrganizationId), ("b", pharmacy.BranchId), ("m", medicine), ("batch", batch), ("s", sequence), ("d", delta), ("u", pharmacy.OwnerId));
        }

        pharmacy.SetClock("2026-08-12T12:00:00");
        var losses = await pharmacy.Owner.ReportAsync("inventory/losses?preset=Today&type=StocktakeVariance");
        losses.Items().Select(r => r.GetProperty("costValue").GetDecimal()).Should().Equal(25, -12.5m);
        losses["totals"].GetProperty("costValue").GetDecimal().Should().Be(12.5m);
        var summary = (await pharmacy.Owner.ReportAsync("operating-summary?preset=Today")).Items().ToDictionary(r => r.GetProperty("line").GetString()!, r => r.GetProperty("amount").GetDecimal());
        (summary["stocktakeVarianceValue"], summary["contributionAfterExpenses"]).Should().Be((-12.5m, -12.5m));
    }

    [Fact] // RC-04: a batch is rounded as a whole, its movements one by one
    public async Task The_roll_forward_shows_what_rounding_makes()
    {
        var drawer = await pharmacy.DrawerAsync();
        pharmacy.SetClock("2026-09-01T10:00:00");
        var (medicine, _) = await MedicineAsync(4, 0.3333m, units: 3);
        pharmacy.SetClock("2026-09-02T10:00:00");
        for (var i = 0; i < 3; i++) await drawer.SoldAsync(4, Line(medicine));

        var report = await pharmacy.Owner.ReportAsync("inventory/roll-forward?preset=Today");
        var values = report.Items().ToDictionary(r => r.GetProperty("line").GetString()!, r => r.GetProperty("value").GetDecimal());
        (values["Sale"], values["Rounding"]).Should().Be((-0.99m, -0.01m));
        values.Where(v => v.Key != "Closing").Sum(v => v.Value).Should().Be(values["Closing"]);
    }

    [Theory] // US-09-04-AC5, US-09-09-AC2, US-09-11-AC2, US-09-12-AC2, US-09-17-AC2, US-09-20-AC2, US-09-21-AC2, TS-09-028, TS-09-060, TS-09-068, TS-09-072, TS-09-092, TS-09-104, TS-09-108
    [InlineData("sales/analysis?preset=Today&groupBy=supplier", "groupBy", "REPORTS.INVALID_GROUP_BY")]
    [InlineData("purchases?preset=Today&groupBy=cashier", "groupBy", "REPORTS.INVALID_GROUP_BY")]
    [InlineData("inventory/losses?preset=Today&type=Theft", "type", "COMMON.VALUE_INVALID")]
    [InlineData("inventory/valuation?asOf=2030-01-01", "asOf", "REPORTS.FUTURE_DATE_NOT_ALLOWED")]
    [InlineData("inventory/valuation?asOf=yesterday", "asOf", "REPORTS.INVALID_DATE_RANGE")]
    [InlineData("inventory/valuation?asOf=2026-01-01&class=Quarantined", "class", "REPORTS.CLASS_NOT_KNOWN")]
    [InlineData("inventory/roll-forward?from=2026-02-01&to=2026-01-01", "from", "REPORTS.INVALID_DATE_RANGE")]
    [InlineData("tax-summary", "from", "REPORTS.INVALID_DATE_RANGE")]
    [InlineData("operating-summary?preset=Tomorrow", "preset", "REPORTS.INVALID_PRESET")]
    public async Task Wrong_parameters_are_refused(string report, string field, string code)
        => (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl(report))).FieldError(field).Should().Be(code);

    [Fact] // VR-09-003 for each of them
    public async Task A_period_of_more_than_a_year_needs_a_background_file()
    {
        foreach (var report in new[] { "sales/analysis", "sales/returns", "tax-summary", "purchases", "inventory/losses", "inventory/roll-forward", "operating-summary", "expenses" })
        {
            (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl(report + "?from=2024-01-01&to=2026-01-01"))).Code.Should().Be("REPORTS.RANGE_REQUIRES_EXPORT", report);
        }

        (await pharmacy.Owner.GetAsync("/api/v1/reports/branch-comparison?from=2024-01-01&to=2026-01-01")).Code.Should().Be("REPORTS.RANGE_REQUIRES_EXPORT");
        var export = await pharmacy.Owner.PostAsync("/api/v1/report-exports", new { reportType = "branch-comparison", parameters = new { from = "2024-01-01", to = "2026-01-01" }, format = "csv" });
        export.Status.Should().Be(202, export.Text);
        await pharmacy.RunExportsAsync();
        (await pharmacy.Owner.GetAsync($"/api/v1/exports/{export.Id}"))["status"].GetString().Should().Be("Completed");
    }

    [Fact] // US-09-20-AC3, TS-09-105, SPEC-09 §11 rule 6; US-09-20-AC1: 10 units of 12.50 are 125.00
    public async Task A_dashboard_has_only_the_tiles_the_user_may_see()
    {
        var url = $"/api/v1/branches/{pharmacy.BranchId}/dashboard";
        async Task<string[]> TilesAsync(TestUser user)
        {
            var answer = await user.GetAsync(url);
            answer.Status.Should().Be(200, answer.Text);
            return [.. Tiles.Where(t => answer.Body.TryGetProperty(t, out _))];
        }

        (await TilesAsync(await pharmacy.UserAsync(SystemRoles.Accountant))).Should().Equal("sales", "profit", "lowStock", "expiry", "openCash");
        (await TilesAsync(await pharmacy.UserAsync(SystemRoles.Pharmacist))).Should().Equal("lowStock", "expiry");
        (await TilesAsync(await pharmacy.UserAsync(SystemRoles.Cashier))).Should().Equal("lowStock");
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        (await manager.GetAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/dashboard")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.GetAsync("/api/v1/dashboard")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var nobody = await pharmacy.UserAsync(SystemRoles.Cashier);
        await pharmacy.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", nobody.Id));
        (await nobody.GetAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        var before = (await manager.GetAsync(url))["expiry"].Numbers("expired", "nearExpiry");
        await MedicineAsync(20, 12.5m, units: 10, expires: PrescriptionData.Today.AddDays(20).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        (await manager.GetAsync(url))["expiry"].Numbers("expired", "nearExpiry").Should().Equal(before[0], before[1] + 125);
        (await manager.ReportAsync("inventory/near-expiry"))["totals"].GetProperty("nearExpiry").GetProperty("costValue").GetDecimal().Should().Be(before[1]!.Value + 125, "the tile and its report agree");

        // The count of the own drawer is blind (SPEC-06 §11), so its cash is not in the figure.
        var cash = (await manager.GetAsync(url))["openCash"];
        cash.GetProperty("withoutOwn").GetBoolean().Should().BeFalse();
        await CashDrawer.OpenAsync(manager, 777);
        var after = (await manager.GetAsync(url))["openCash"];
        after.Numbers("sessionCount", "cash").Should().Equal(cash.Numbers("sessionCount", "cash"));
        after.GetProperty("withoutOwn").GetBoolean().Should().BeTrue();
        (await pharmacy.Owner.GetAsync(url))["openCash"].GetProperty("cash").GetDecimal().Should().Be(cash.GetProperty("cash").GetDecimal() + 777);
    }

    [Fact] // US-09-21-AC3, TS-09-109, BR-09-014
    public async Task Several_branches_are_for_holders_of_the_permission_and_only_their_branches()
    {
        foreach (var role in new[] { SystemRoles.Manager, SystemRoles.Accountant })
        {
            var user = await pharmacy.UserAsync(role, allBranches: true);
            foreach (var url in new[] { "/api/v1/reports/branch-comparison?preset=Today", "/api/v1/reports/operating-summary?preset=Today", "/api/v1/dashboard" })
            {
                (await user.GetAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED", role);
            }
        }

        var owner = await pharmacy.UserAsync(SystemRoles.Owner); // of one branch
        (await owner.GetAsync("/api/v1/reports/branch-comparison?preset=Today")).Items().Select(r => r.GetProperty("branch").GetProperty("code").GetString()).Should().Equal("CAI01");
        (await owner.GetAsync("/api/v1/reports/supplier-aging")).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "that one adds up everything");
        (await pharmacy.Owner.GetAsync("/api/v1/reports/branch-comparison?preset=Today")).Items().Should().HaveCount(2);
    }
}

/// <summary>Differences that a real stocktake posted (US-04-25) in the reports of Finance.</summary>
public sealed class StocktakeReportTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    [Fact] // US-09-11-AC1, US-09-09-AC1, US-09-21-AC1, FR-09-029, FR-09-048, RC-04
    public async Task A_posted_stocktake_is_a_loss_where_goods_are_missing_and_lowers_it_where_more_were_found()
    {
        var medicine = await MedicineAsync();
        var (missing, more, right) = (await Pharmacy.BatchAsync(medicine, 10, Today.AddYears(1), 12.5m), await Pharmacy.BatchAsync(medicine, 10, Today.AddYears(2), 4), await Pharmacy.BatchAsync(medicine, 10, Today.AddYears(3), 7));
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, missing, 7));
        Ok(await CountAsync(stocktake.Id, more, 12));
        Ok(await CountAsync(stocktake.Id, right, 10));
        Ok(await SubmitAsync(stocktake.Id));
        (await Pharmacy.Owner.ReportAsync("inventory/losses?preset=Today")).Items().Should().BeEmpty("nothing is posted before the approval");
        var before = (await Pharmacy.Owner.ReportAsync("inventory/valuation"))["totals"].GetProperty("value").GetDecimal();
        Ok(await ApproveAsync(stocktake.Id));

        var losses = await Pharmacy.Owner.ReportAsync("inventory/losses?preset=Today&sort=-costValue");
        losses.Items().Select(r => (r.GetProperty("type").GetString(), r.GetProperty("quantity").GetInt32(), r.GetProperty("costValue").GetDecimal())).Should().Equal(("StocktakeVariance", 3, 37.5m), ("StocktakeVariance", -2, -8m));
        losses.Items().Select(r => r.GetProperty("loss")).Should().OnlyContain(l => l.GetProperty("documentType").GetString() == "Stocktake" && l.GetProperty("documentId").GetGuid() == stocktake.Id
            && l.GetProperty("documentNumber").GetString() == stocktake["number"].GetString());
        losses["totals"].Numbers("quantity", "costValue").Should().Equal(1, 29.5m);
        losses["totals"].GetProperty("types").EnumerateArray().Single(x => x.GetProperty("type").GetString() == "StocktakeVariance").Numbers("quantity", "costValue").Should().Equal(1, 29.5m);

        var changes = (await Pharmacy.Owner.ReportAsync("inventory/roll-forward?preset=Today")).Items().ToDictionary(r => r.GetProperty("line").GetString()!, r => r.Numbers("quantity", "value"));
        changes["StocktakeVariance"].Should().Equal(-1, -29.5m);
        changes["Closing"][1].Should().Be(before - 29.5m).And.Be((await Pharmacy.Owner.ReportAsync("inventory/valuation"))["totals"].GetProperty("value").GetDecimal());
        var summary = (await Pharmacy.Owner.ReportAsync("operating-summary?preset=Today")).Items().ToDictionary(r => r.GetProperty("line").GetString()!, r => r.GetProperty("amount").GetDecimal());
        (summary["stocktakeVarianceValue"], summary["writeOffLoss"], summary["contributionAfterExpenses"]).Should().Be((-29.5m, 0m, -29.5m));
    }
}
