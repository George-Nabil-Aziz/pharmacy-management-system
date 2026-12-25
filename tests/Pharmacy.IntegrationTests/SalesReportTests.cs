using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.Modules.Sales.Contracts;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The report framework, daily sales and gross profit (US-09-01, US-09-03, US-09-05, US-09-18). Sales are made through the API on
/// a day chosen with the clock; every test has its own days. The worked example of the specification: ReferenceDayTests.
/// </summary>
public sealed class SalesReportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    public Task InitializeAsync() => pharmacy.PricesIncludeTaxAsync(false);

    public async Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        await pharmacy.AssertSalesAsync();
    }

    /// <summary>A medicine sold by the piece, with one batch.</summary>
    private async Task<Guid> MedicineAsync(decimal price, decimal cost, decimal taxRate = 0, string? name = null, Guid? category = null)
    {
        var medicine = (await pharmacy.MedicineAsync(new
        {
            tradeNameEn = name ?? CatalogData.Unique("Medicine"), packSize = 1, price = new { packPrice = price }, prescriptionClass = "OTC", categoryId = category, taxCategoryId = await pharmacy.TaxAsync(taxRate),
        })).Id;
        await pharmacy.BatchAsync(medicine, 1000, Date("2029-01-01"), cost);
        return medicine;
    }

    [Fact] // US-09-01-AC1, TS-09-001
    public async Task A_sale_belongs_to_the_business_date_in_Cairo()
    {
        var drawer = await pharmacy.DrawerAsync();
        var medicine = await MedicineAsync(10, 1);
        pharmacy.SetClock("2026-11-16T21:59:30");
        await drawer.SoldAsync(10, Line(medicine));
        pharmacy.SetClock("2026-11-16T22:00:30"); // 00:00:30 in Cairo
        await drawer.SoldAsync(20, Line(medicine, 2));

        foreach (var (date, net) in new[] { ("2026-11-16", 10m), ("2026-11-17", 20m) })
        {
            (await pharmacy.Owner.ReportAsync($"sales/daily?from={date}&to={date}"))["totals"].Numbers("saleCount", "netSales").Should().Equal(1, net);
        }

        (await pharmacy.Owner.ReportAsync("sales/daily?preset=Today"))["meta"].GetProperty("to").GetString().Should().Be("2026-11-17", "that is the date in Cairo");
    }

    [Fact] // US-09-01-AC2
    public async Task Presets_follow_the_first_day_of_the_week_in_the_settings()
    {
        pharmacy.SetClock("2026-11-09T10:00:00");
        (await PeriodAsync("ThisWeek")).Should().Be("2026-11-07/2026-11-09 ThisWeek");
        (await PeriodAsync("LastMonth")).Should().Be("2026-10-01/2026-10-31 LastMonth");
        (await PeriodAsync("Last7Days")).Should().Be("2026-11-03/2026-11-09 Last7Days");

        await pharmacy.SetAsync("/api/v1/settings/organization", "ReportWeekStartDay", "Sunday");
        (await PeriodAsync("ThisWeek")).Should().Be("2026-11-08/2026-11-09 ThisWeek");
        await pharmacy.SetAsync("/api/v1/settings/organization", "ReportWeekStartDay", "Saturday");

        async Task<string> PeriodAsync(string preset)
        {
            var meta = (await pharmacy.Owner.ReportAsync($"sales/daily?preset={preset}"))["meta"];
            return $"{meta.GetProperty("from").GetString()}/{meta.GetProperty("to").GetString()} {meta.GetProperty("preset").GetString()}";
        }
    }

    [Fact] // US-09-01-AC3, AC4, TS-09-003, TS-09-004, US-09-18-AC2, TS-09-096
    public async Task Wrong_parameters_are_refused()
    {
        pharmacy.SetClock("2026-11-09T10:00:00");
        foreach (var (query, field, code) in new[]
        {
            ("from=2026-11-09&to=2026-11-01", "from", "REPORTS.INVALID_DATE_RANGE"), ("from=2026-11-01", "from", "REPORTS.INVALID_DATE_RANGE"), ("", "from", "REPORTS.INVALID_DATE_RANGE"),
            ("from=2026-11-01&to=2026-11-10", "to", "REPORTS.FUTURE_DATE_NOT_ALLOWED"),
            ("preset=Today&from=2026-11-09", "preset", "REPORTS.INVALID_PRESET"), ("preset=Tomorrow", "preset", "REPORTS.INVALID_PRESET"),
            ("preset=Today&pageSize=101", "page", "REPORTS.INVALID_PAGINATION"), ("preset=Today&page=0", "page", "REPORTS.INVALID_PAGINATION"), ("preset=Today&sort=cogs", "sort", "REPORTS.INVALID_PAGINATION"),
            ("preset=Today&format=xlsx", "format", "REPORTS.UNSUPPORTED_FORMAT"),
        })
        {
            (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl("sales/daily?" + query))).FieldError(field).Should().Be(code, query);
        }

        (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl("profit?preset=Today&groupBy=cashier"))).FieldError("groupBy").Should().Be("REPORTS.INVALID_GROUP_BY");

        foreach (var (from, status) in new[] { ("2025-11-09", 200), ("2025-11-08", 422), ("2025-01-01", 422) }) // 366, 367 and 678 days
        {
            var answer = await pharmacy.Owner.GetAsync(pharmacy.ReportUrl($"sales/daily?from={from}&to=2026-11-09"));
            (answer.Status, answer.Code).Should().Be((status, status == 200 ? null : "REPORTS.RANGE_REQUIRES_EXPORT"), from);
        }
    }

    [Fact] // US-09-01-AC5, TS-09-005
    public async Task Totals_cover_every_page()
    {
        var drawer = await pharmacy.DrawerAsync();
        var medicine = await MedicineAsync(10, 1);
        for (var day = Date("2026-01-10"); day <= Date("2026-02-08"); day = day.AddDays(1))
        {
            pharmacy.SetClock(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T10:00:00");
            await drawer.SoldAsync(10, Line(medicine));
        }

        var page = await pharmacy.Owner.ReportAsync("sales/daily?from=2026-01-10&to=2026-02-08&page=2&pageSize=10");
        page.Items().Select(r => r.GetProperty("businessDate").GetString()).Should().HaveCount(10).And.StartWith("2026-01-20");
        (page["page"].GetInt32(), page["pageSize"].GetInt32(), page["totalCount"].GetInt32(), page["totals"].GetProperty("netSales").GetDecimal()).Should().Be((2, 10, 30, 300m));
        var meta = page["meta"];
        (meta.GetProperty("timeZone").GetString(), meta.GetProperty("currency").GetString(), meta.GetProperty("businessDate").GetString()).Should().Be(("Africa/Cairo", "EGP", "2026-02-08"));
        meta.GetProperty("dataAsOf").GetDateTimeOffset().Should().BeOnOrBefore(meta.GetProperty("generatedAt").GetDateTimeOffset());

        var newest = await pharmacy.Owner.ReportAsync("sales/daily?from=2026-01-10&to=2026-02-08&sort=-businessDate&pageSize=1");
        newest.Items()[0].GetProperty("businessDate").GetString().Should().Be("2026-02-08");
    }

    [Fact] // SPEC-09 §6.2: grossSales and discounts are without tax
    public async Task Prices_with_tax_are_reported_without_it()
    {
        await pharmacy.PricesIncludeTaxAsync(true);
        var drawer = await pharmacy.DrawerAsync(SystemRoles.Owner);
        var medicine = await MedicineAsync(57, 20, taxRate: 14); // 50.00 without tax
        pharmacy.SetClock("2026-05-01T10:00:00");
        await drawer.SoldAsync(102.6m, Line(medicine, 2, discount: Percent(10)));

        var row = (await pharmacy.Owner.ReportAsync("sales/daily?preset=Today"))["totals"];
        row.Numbers(Daily).Should().Equal(1, 100, 10, 0, 90, 12.6m, 0, 0, 90);
        row.Method("Cash").Should().Equal(102.6m, 0);
    }

    [Fact] // US-09-03-AC4, TS-09-020, and the tax of a return (SPEC-09 §6.2)
    public async Task A_return_counts_on_its_own_date()
    {
        var drawer = await pharmacy.DrawerAsync();
        var medicine = await MedicineAsync(100, 35, taxRate: 14);
        pharmacy.SetClock("2026-10-30T10:00:00");
        var sale = await drawer.SoldAsync(228, Line(medicine, 2));
        pharmacy.SetClock("2026-11-02T10:00:00");
        const string october = "sales/daily?from=2026-10-01&to=2026-10-31";
        var before = await pharmacy.Owner.ReportAsync(october);

        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(2)]));

        var after = await pharmacy.Owner.ReportAsync(october);
        after["totals"].GetRawText().Should().Be(before["totals"].GetRawText());
        after["totals"].Numbers(Daily).Should().Equal(1, 200, 0, 0, 200, 28, 0, 0, 200);
        var row = (await pharmacy.Owner.ReportAsync("sales/daily?preset=Today")).Items().Should().ContainSingle().Subject;
        row.Numbers(Daily).Should().Equal(0, 0, 0, 200, -200, -28, 0, 0, null);
        row.Method("Cash").Concat(row.Method("Card")).Should().Equal(0, 228, 0, 0);
    }

    [Fact] // US-09-05-AC5, TS-09-035, BR-09-005; a return that waits for its approval is in no figure
    public async Task Costs_come_back_on_the_day_of_the_restock()
    {
        var (cashier, manager) = (await pharmacy.DrawerAsync(), await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Manager), 2000));
        var medicine = await MedicineAsync(50, 35);
        pharmacy.SetClock("2026-05-20T10:00:00");
        var sale = await cashier.SoldAsync(2000, Line(medicine, 40));
        var pending = Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(2)]));
        var discarded = Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(1)]));
        var waiting = Completed(await cashier.ReturnAsync(sale.Id, [sale.Back(30)]));
        waiting["status"].GetString().Should().Be("PendingApproval");
        (await manager.User.InspectAsync(discarded, "Discarded")).Status.Should().Be(200);
        const string profit = "profit?from=2026-05-20&to=2026-05-21";

        (await pharmacy.Owner.ReportAsync("profit?preset=Today"))["totals"].Numbers(Profit).Should().Equal(1850, 1400, 0, 1400, 450, 24.32m);
        pharmacy.SetClock("2026-05-21T10:00:00");
        (await manager.User.InspectAsync(pending, "Restocked")).Status.Should().Be(200);

        var rows = (await pharmacy.Owner.ReportAsync(profit)).Items();
        rows[0].Numbers(Profit).Should().Equal(1850, 1400, 0, 1400, 450, 24.32m);
        rows[1].Numbers(Profit).Should().Equal(0, 0, 70, -70, 70, null);

        (await manager.ApproveAsync(waiting.Id)).Status.Should().Be(200);
        rows = (await pharmacy.Owner.ReportAsync(profit)).Items();
        rows[0].Numbers(Profit).Should().Equal([1850, 1400, 0, 1400, 450, 24.32m], "the return belongs to the day of its approval");
        rows[1].Numbers(Profit).Should().Equal(-1500, 0, 70, -70, -1430, null); // no margin of negative net sales (BR-09-007)
    }

    [Fact] // US-09-05-AC4: net sales of zero after a return that was thrown away
    public async Task A_discarded_return_leaves_its_cost_without_a_margin()
    {
        var drawer = await pharmacy.DrawerAsync();
        var medicine = await MedicineAsync(50, 35, name: CatalogData.Unique("E"));
        pharmacy.SetClock("2026-05-10T10:00:00");
        var sale = await drawer.SoldAsync(50, Line(medicine));
        (await pharmacy.Owner.InspectAsync(Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(1)])), "Discarded")).Status.Should().Be(200);

        var row = (await pharmacy.Owner.ReportAsync("profit?groupBy=medicine&preset=Today")).Items().Should().ContainSingle().Subject;
        row.Numbers(Profit).Should().Equal(0, 35, 0, 35, -35, null);
        row.GetProperty("negativeMargin").GetBoolean().Should().BeTrue();
    }

    [Fact] // US-09-05-AC3, TS-09-033, and the margin without net sales (BR-09-007)
    public async Task Losses_are_marked_and_can_be_filtered()
    {
        var drawer = await pharmacy.DrawerAsync(SystemRoles.Owner);
        var (good, loss, gift) = (await MedicineAsync(50, 35), await MedicineAsync(10, 12, name: CatalogData.Unique("D")), await MedicineAsync(50, 35, name: CatalogData.Unique("E")));
        pharmacy.SetClock("2026-04-01T10:00:00");
        await drawer.SoldAsync(50, Line(good));
        await drawer.SoldAsync(10, Line(loss));

        var only = await pharmacy.Owner.ReportAsync("profit?groupBy=medicine&negativeOnly=true&preset=Today");
        var row = only.Items().Should().ContainSingle().Subject;
        row.GetProperty("medicine").GetProperty("id").GetGuid().Should().Be(loss);
        row.Numbers("grossProfit", "grossMarginPct").Should().Equal(-2, -20);
        row.GetProperty("negativeMargin").GetBoolean().Should().BeTrue();
        only["totals"].Numbers("netSales", "grossProfit").Should().Equal(10, -2);

        Completed(await drawer.SellAsync(0, [Line(gift, discount: Percent(100))], []));
        var all = await pharmacy.Owner.ReportAsync("profit?groupBy=medicine&preset=Today&sort=grossProfit");
        all.Items()[0].Numbers(Profit).Should().Equal(0, 35, 0, 35, -35, null);
        all.Items().Select(r => r.GetProperty("negativeMargin").GetBoolean()).Should().Equal(true, true, false);
    }

    [Fact] // Edge cases of US-09-05: rounding for each batch, two batches in one line, and profit by category
    public async Task Costs_are_rounded_for_each_batch()
    {
        var drawer = await pharmacy.DrawerAsync();
        var category = await pharmacy.CategoryAsync(CatalogData.Unique("Analgesics"));
        var first = (await pharmacy.MedicineAsync(new { packSize = 1, price = new { packPrice = 4 }, prescriptionClass = "OTC", categoryId = category, taxCategoryId = await pharmacy.TaxAsync(0) })).Id;
        await pharmacy.BatchAsync(first, 3, Date("2027-06-01"), 0.3333m);
        await pharmacy.BatchAsync(first, 5, Date("2027-07-01"), 2);
        var second = await MedicineAsync(10, 0, category: category); // free goods
        pharmacy.SetClock("2026-04-10T10:00:00");
        await drawer.SoldAsync(30, Line(first, 5), Line(second));

        var row = (await pharmacy.Owner.ReportAsync("profit?groupBy=category&preset=Today")).Items().Should().ContainSingle().Subject;
        row.GetProperty("category").GetProperty("id").GetGuid().Should().Be(category);
        row.Numbers(Profit).Should().Equal(30, 5, 0, 5, 25, 83.33m); // 1.00 (0.9999 rounded) + 4.00 + 0.00
    }

    [Fact] // US-09-03-AC3, TS-09-019, TS-09-036, FR-09-012, SAC-09-02: RC-01, RC-02, RC-03, RC-05, RC-09
    public async Task Every_view_of_random_sales_voids_and_returns_adds_up_to_the_same_figures()
    {
        var random = new Random(9017);
        await pharmacy.PricesIncludeTaxAsync(true);
        var drawer = await pharmacy.DrawerAsync(SystemRoles.Owner);
        var medicines = new List<Guid>();
        for (var i = 0; i < 6; i++) medicines.Add(await MedicineAsync(random.Next(100, 9999) / 100m, random.Next(1, 500000) / 10000m, taxRate: i % 2 == 0 ? 14 : 0));
        for (var i = 0; i < 40; i++)
        {
            pharmacy.SetClock($"2026-03-0{1 + (i % 5)}T10:00:00");
            object[] lines = [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => Line(medicines[random.Next(6)], random.Next(1, 8), discount: random.Next(2) == 0 ? null : Percent(random.Next(1, 4000) / 100m)))];
            var total = (await drawer.SellAsync(0, lines, []))["quote"].GetProperty("totalAmount").GetDecimal();
            var card = random.Next(3) switch { 0 => 0, 1 => total, _ => decimal.Round(total / 3, 2) };
            object[] payments = card == 0 ? [Cash(total)] : card == total ? [Card(total)] : [Card(card), Cash(total)];
            var sale = Completed(await drawer.SellAsync(total, lines, payments));
            switch (random.Next(5))
            {
                case 0:
                    (await pharmacy.Owner.VoidAsync(sale.Id)).Status.Should().Be(200);
                    break;
                case 1 or 2:
                    await ReturnAsync(sale, random.Next(lines.Length));
                    break;
            }
        }

        // Part of a line, on the day of the sale or later, inspected on a later day or not at all.
        async Task ReturnAsync(ApiResponse sale, int line)
        {
            var back = sale.Back(random.Next(1, sale["lines"][line].GetProperty("quantityBaseUnits").GetInt32() + 1), line);
            pharmacy.SetClock($"2026-03-0{random.Next(5, 7)}T11:00:00");
            var quote = await drawer.User.PostAsync(pharmacy.Url($"/{sale.Id}/return-quote"), new { lines = new[] { back } });
            object[] refunds = [.. quote["refunds"].EnumerateArray().Select(r => (Method: r.GetProperty("method").GetString(), Amount: r.GetProperty("amount").GetDecimal())).Select(r => r.Method == "Card" ? CardRefund(r.Amount) : CashRefund(r.Amount))];
            var done = Completed(await drawer.ReturnAsync(sale.Id, [back], refunds));
            pharmacy.SetClock($"2026-03-0{random.Next(6, 8)}T12:00:00");
            var disposition = random.Next(3) switch { 0 => "Discarded", 1 => null, _ => "Restocked" };
            if (disposition is not null) (await pharmacy.Owner.InspectAsync(done, disposition)).Status.Should().Be(200);
        }

        pharmacy.SetClock("2026-03-08T10:00:00");
        const string period = "from=2026-03-01&to=2026-03-07";
        const string dates = "BETWEEN '2026-03-01' AND '2026-03-07'";
        var daily = await pharmacy.Owner.ReportAsync("sales/daily?" + period);
        foreach (var row in daily.Items().Append(daily["totals"]))
        {
            var n = row.Numbers("grossSales", "discounts", "salesReturns", "netSales", "netTaxCollected");
            n[3].Should().Be(n[0] - n[1] - n[2]);
            var (cash, card) = (row.Method("Cash"), row.Method("Card"));
            (n[3] + n[4]).Should().Be(cash[0] - cash[1] + card[0] - card[1], "what was sold is what was paid (RC-03)");
        }

        foreach (var field in new[] { "saleCount", "grossSales", "discounts", "salesReturns", "netSales", "netTaxCollected", "voidCount", "voidedAmount" })
        {
            daily["totals"].GetProperty(field).GetDecimal().Should().Be(daily.Items().Sum(r => r.GetProperty(field).GetDecimal()), field);
        }

        var totals = daily["totals"].Numbers("salesReturns", "voidCount");
        totals.Should().OnlyContain(n => n > 0, "the data has returns and voids");
        var net = await pharmacy.ScalarAsync<decimal>($"""
            SELECT (SELECT sum(net_amount) FROM sales.sales WHERE status <> 'Voided' AND business_date {dates}) - (SELECT sum(refund_total - tax_refund_total) FROM sales.sales_returns WHERE status = 'Completed' AND business_date {dates})
            """);
        daily["totals"].GetProperty("netSales").GetDecimal().Should().Be(net);
        var cost = await pharmacy.ScalarAsync<decimal>($"SELECT -sum(round(quantity_delta * unit_cost, 2)) FROM inventory.stock_movements WHERE type IN ('Sale', 'SaleVoid', 'SalesReturn') AND business_date {dates}");
        foreach (var group in new[] { "day", "medicine", "category" })
        {
            var profit = await pharmacy.Owner.ReportAsync($"profit?groupBy={group}&{period}");
            profit["totals"].Numbers("netSales", "cogs").Should().Equal([net, cost], "the cost is what the stock ledger says (RC-05)");
            profit["totals"].GetProperty("cogsRestocked").GetDecimal().Should().BePositive("the data has restocked returns");
            profit.Items().Sum(r => r.GetProperty("grossProfit").GetDecimal()).Should().Be(profit["totals"].GetProperty("grossProfit").GetDecimal(), group);
        }
    }

    [Fact] // US-09-01-AC6, AC8, TS-09-006, TS-09-008, US-09-03-AC5, TS-09-021, US-09-05-AC6; US-09-03-AC6 and US-09-05-AC7 without the second organization (D-03)
    public async Task Reports_need_their_permission_and_the_branch()
    {
        var (cashier, inventory, manager) = (await pharmacy.UserAsync(SystemRoles.Cashier), await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Manager));
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        foreach (var report in new[] { "sales/daily", "profit", "cash-reconciliation" })
        {
            (await cashier.GetAsync(pharmacy.ReportUrl(report + "?preset=Today"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED", report);
            (await inventory.GetAsync(pharmacy.ReportUrl(report + "?preset=Today"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED", report);
            (await pharmacist.GetAsync(pharmacy.ReportUrl(report + "?preset=Today"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED", report);
        }

        foreach (var report in new[] { "inventory/valuation", "inventory/near-expiry" })
        {
            (await pharmacist.GetAsync(pharmacy.ReportUrl(report))).Status.Should().Be(200, report); // owner decision of 2026-12-25
            (await cashier.GetAsync(pharmacy.ReportUrl(report))).Code.Should().Be("IDENTITY.PERMISSION_DENIED", report);
        }

        foreach (var report in new[] { "sales/daily?preset=Today", "profit?preset=Today", "cash-reconciliation?preset=Today", "inventory/valuation", "inventory/near-expiry" })
        {
            (await manager.ReportAsync(report)).Status.Should().Be(200);
            var other = await manager.GetAsync(pharmacy.ReportUrl(report, pharmacy.OtherBranchId));
            (other.Status, other.Code).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"), report);
            other.Text.Should().NotContain("totals");
            (await manager.GetAsync(pharmacy.ReportUrl(report, Guid.NewGuid()))).Code.Should().Be("ORG.BRANCH_NOT_FOUND", report);
        }
    }

    [Fact] // US-09-18-AC1, AC3, TS-09-095, TS-09-097, SEC-I-07
    public async Task A_file_has_the_rows_of_the_report_is_harmless_and_audited()
    {
        var name = CatalogData.Unique("=HYPERLINK(1),\"x\"");
        var (drawer, inventory, manager) = (await pharmacy.DrawerAsync(), await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Manager));
        var (risky, plain) = (await MedicineAsync(12.5m, 13, name: name), await MedicineAsync(3, 1));
        pharmacy.SetClock("2026-06-01T10:00:00");
        await drawer.SoldAsync(128, Line(risky, 10), Line(plain));
        const string query = "profit?groupBy=medicine&preset=Today&sort=grossProfit";

        var json = await manager.ReportAsync(query);
        var csv = await manager.CsvAsync(query + "&format=csv");

        csv.Should().HaveCount(4, "a header, two rows and the totals");
        csv[1][1].Should().Be("'" + name, "a spreadsheet must not run it");
        foreach (var (line, row) in csv.Skip(1).Zip(json.Items().Append(json["totals"])))
        {
            line.Skip(3).Should().Equal(row.Numbers(Profit).Select(n => n?.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        csv[1].Skip(3).Should().Equal("125.00", "130.00", "0.00", "130.00", "-5.00", "-4.00"); // 10 x 12.50
        var audited = JsonDocument.Parse(await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'FINANCE.REPORT_EXPORTED' AND actor_user_id = @u", ("u", manager.Id))).RootElement;
        (audited.GetProperty("report").GetString(), audited.GetProperty("rowCount").GetInt32(), audited.GetProperty("outcome").GetString(), audited.GetProperty("format").GetString()).Should().Be(("profit-by-medicine", 2, "Completed", "csv"));
        audited.GetProperty("parameters").GetProperty("groupBy").GetString().Should().Be("medicine");

        var denied = await inventory.GetAsync(pharmacy.ReportUrl("inventory/valuation?format=csv"));
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), "it needs reports.export too");
        (await manager.GetAsync(pharmacy.ReportUrl("inventory/valuation?format=csv", pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'FINANCE.REPORT_EXPORTED' AND actor_user_id = @u", ("u", inventory.Id))).Should().Be(0);
    }

    private sealed class SlowSales : ISalesReporting
    {
        // What Npgsql throws after 30 seconds.
        private static Task<T> TimeOut<T>() => Task.FromException<T>(new NpgsqlException("Exception while reading from stream", new TimeoutException()));

        public Task<IReadOnlyList<SalesDay>> GetDaysAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken) => TimeOut<IReadOnlyList<SalesDay>>();

        public Task<IReadOnlyDictionary<DateOnly, SalesAmounts>> GetAmountsByDayAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken) => TimeOut<IReadOnlyDictionary<DateOnly, SalesAmounts>>();

        public Task<IReadOnlyDictionary<Guid, SalesAmounts>> GetAmountsByMedicineAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken) => TimeOut<IReadOnlyDictionary<Guid, SalesAmounts>>();

        public Task<IReadOnlyList<ClosedCashSession>> GetClosedCashSessionsAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken) => TimeOut<IReadOnlyList<ClosedCashSession>>();
    }

    [Fact] // SPEC-09 §12, NFR-09-007
    public async Task A_query_that_takes_too_long_is_reported()
    {
        await using var slow = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ISalesReporting, SlowSales>()));
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u LIMIT 1", ("u", pharmacy.OwnerId));
        using var client = slow.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", slow.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session));

        var answer = await TestUser.ReadAsync(await client.GetAsync(new Uri(pharmacy.ReportUrl("sales/daily?preset=Today"), UriKind.Relative)));

        (answer.Status, answer.Code).Should().Be((503, "REPORTS.QUERY_TIMEOUT"));
    }
}
