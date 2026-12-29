using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The stored figures of each day (US-09-02), with the worked example of SPEC-09 §6.3.</summary>
public sealed class DailySummaryTests(ReferenceDay day) : IClassFixture<ReferenceDay>, IAsyncLifetime
{
    private TestPharmacy Pharmacy => day.Pharmacy;

    private string Projections(Guid? branch = null) => Pharmacy.ReportUrl("projections", branch);

    public Task InitializeAsync()
    {
        Pharmacy.SetClock("2026-11-10T10:00:00");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => InitializeAsync();

    private Task RunAsync() => Pharmacy.Factory.Services.GetServices<IBackgroundJob>().OfType<DailySummaryJob>().Single().RunAsync(CancellationToken.None);

    private async Task<Dictionary<string, JsonElement>> RowAsync(string date)
        => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(await Pharmacy.ScalarAsync<string>(
            "SELECT to_jsonb(d)::text FROM finance.daily_branch_summaries d WHERE branch_id = @b AND business_date = @d", ("b", Pharmacy.BranchId), ("d", Date(date))))!;

    private static decimal[] Numbers(Dictionary<string, JsonElement> row, params string[] columns) => [.. columns.Select(c => row[c].GetDecimal())];

    private FiguresBranch Branch => new(Pharmacy.OrganizationId, Pharmacy.BranchId, "Africa/Cairo");

    private static readonly string[] Reference = ["sale_count", "gross_sales", "discounts", "sales_returns", "net_sales", "cogs_sold", "cogs_restocked", "cogs", "gross_profit", "expenses", "write_off_loss", "void_count", "voided_amount",
        "cash_received", "cash_refunded", "card_received", "card_refunded", "tax_on_sales", "return_count", "supplier_payments", "purchases", "cash_variance_total"];

    [Fact] // US-09-02-AC1, AC2, TS-09-009, TS-09-010, SAC-09-01
    public async Task The_row_of_a_day_has_the_figures_of_the_worked_example_however_often_it_is_made()
    {
        await RunAsync();

        var row = await RowAsync("2026-11-09");
        Numbers(row, Reference).Should().Equal(2, 600, 20, 100, 480, 410, 70, 340, 140, 150, 35, 1, 50, 480, 100, 114, 0, 14, 1, 1000, 240, -5);
        var figures = (await Pharmacy.Factory.Services.GetRequiredService<DailySummaries>().ReadAsync(Branch, Date("2026-11-09"), Date("2026-11-09"), CancellationToken.None)).Values.Single();
        (figures.ContributionAfterExpenses, figures.CashFlowFromSales, figures.NetCashFlow, figures.GrossMarginPct).Should().Be((-45m, 494m, -656m, 29.17m));

        await RunAsync();
        await Task.WhenAll(RunAsync(), RunAsync(), RunAsync());
        (await RowAsync("2026-11-09")).Should().BeEquivalentTo(row, o => o.ComparingByMembers<JsonElement>().Using<JsonElement>(c => c.Subject.GetRawText().Should().Be(c.Expectation.GetRawText())).WhenTypeIs<JsonElement>());
        row["version"].GetInt32().Should().Be(1);
    }

    [Fact] // US-09-02-AC3, TS-09-011, FR-09-009, SPEC-09 §13 case 17. A sale is voided only on its own date (BR-06-017), so an expense is what comes late
    public async Task A_late_document_changes_its_own_day_only()
    {
        await RunAsync();
        var (before, other) = (await RowAsync("2026-11-08"), await RowAsync("2026-11-09"));
        var sale = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM sales.sales WHERE business_date = '2026-11-09' AND total_amount = 114");
        (await day.Manager.VoidAsync(sale)).Code.Should().Be("SALES.SALE_NOT_VOIDABLE");
        var category = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM finance.expense_categories LIMIT 1");
        var expense = await day.Manager.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/expenses",
            new { expenseCategoryId = category, amount = 30, expenseDate = "2026-11-08", paymentMethod = "Card", paymentSource = "External", description = "Found today" }, key: CashDrawer.NewKey());
        expense.Status.Should().Be(201, expense.Text);

        // Whoever reads before the job has run already gets it.
        var live = await Pharmacy.Factory.Services.GetRequiredService<DailySummaries>().ReadAsync(Branch, Date("2026-11-08"), Date("2026-11-08"), CancellationToken.None);
        live.Values.Single()[DailyMetric.Expenses].Should().Be(before["expenses"].GetDecimal() + 30);
        Pharmacy.SetClock("2026-11-10T10:01:00");
        await RunAsync();

        var after = await RowAsync("2026-11-08");
        after["expenses"].GetDecimal().Should().Be(before["expenses"].GetDecimal() + 30);
        after["version"].GetInt32().Should().Be(before["version"].GetInt32() + 1);
        after["last_recomputed_at"].GetDateTimeOffset().Should().BeAfter(before["last_recomputed_at"].GetDateTimeOffset());
        (await RowAsync("2026-11-09"))["version"].GetInt32().Should().Be(other["version"].GetInt32());

        (await day.Manager.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/expenses/{expense.Id}/reverse", new { reason = "Private purchase" }, key: CashDrawer.NewKey())).Status.Should().Be(200);
        await RunAsync();
        (await RowAsync("2026-11-08"))["expenses"].GetDecimal().Should().Be(after["expenses"].GetDecimal(), "a reversal counts today");
        (await RowAsync("2026-11-10"))["expenses"].GetDecimal().Should().Be(-30);
    }

    [Fact] // US-09-02-AC4, TS-09-012, FR-09-008, SAC-09-04
    public async Task The_nightly_check_repairs_a_wrong_row_and_tells_the_owners()
    {
        await RunAsync();
        var manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        await Pharmacy.ExecuteAsync("UPDATE finance.daily_branch_summaries SET gross_sales = 590 WHERE branch_id = @b AND business_date = '2026-11-09'", ("b", Pharmacy.BranchId)); // net sales 470.00
        Pharmacy.SetClock("2026-11-12T23:30:00"); // 01:30 in Cairo
        await RunAsync();
        Numbers(await RowAsync("2026-11-09"), "net_sales").Should().Equal(470);

        Pharmacy.SetClock("2026-11-13T00:10:00");
        await RunAsync();
        await RunAsync();

        Numbers(await RowAsync("2026-11-09"), "net_sales").Should().Equal(480);
        const string recipients = "SELECT count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id WHERE n.type = 'FIGURES_DRIFT_DETECTED' AND r.user_id = @u";
        (await Pharmacy.ScalarAsync<long>(recipients, ("u", Pharmacy.OwnerId))).Should().Be(1, "once a night");
        (await Pharmacy.ScalarAsync<long>(recipients, ("u", manager.Id))).Should().Be(0);
        Pharmacy.SetClock("2026-11-10T10:00:00");
        var state = await Pharmacy.Owner.GetAsync(Projections());
        state["lastNightCheck"].GetString().Should().Be("2026-11-13");
        var found = state["differences"].EnumerateArray().Single();
        (found.GetProperty("businessDate").GetString(), found.GetProperty("metric").GetString()).Should().Be(("2026-11-09", "grossSales"));
        found.Numbers("stored", "calculated").Should().Equal(590, 600);
    }

    [Fact] // US-09-02-AC5, AC6, TS-09-014, TS-09-015, FR-09-010
    public async Task The_owner_has_a_period_calculated_again()
    {
        await RunAsync();
        await Pharmacy.ExecuteAsync("UPDATE finance.daily_branch_summaries SET expenses = 1 WHERE branch_id = @b AND business_date = '2026-11-09'", ("b", Pharmacy.BranchId));
        Task<ApiResponse> AskAsync(object body, string? key = null) => Pharmacy.Owner.PostAsync(Projections() + "/rebuild", body, key: key ?? CashDrawer.NewKey());
        foreach (var body in new object[] { new { from = "2025-01-01", to = "2026-11-09" }, new { from = "2026-11-09", to = "2026-11-08" }, new { from = "2026-11-09", to = "2026-11-11" }, new { } })
        {
            (await AskAsync(body)).FieldError("from").Should().Be("REPORTS.REBUILD_RANGE_INVALID");
        }

        var period = new { from = "2026-10-01", to = "2026-11-09" };
        var key = CashDrawer.NewKey();
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => AskAsync(period, i == 0 ? key : null)));
        answers.Count(a => a.Status == 202).Should().Be(1);
        answers.Where(a => a.Status != 202).Should().OnlyContain(a => a.Status == 409 && a.Code == "REPORTS.PROJECTION_REBUILD_IN_PROGRESS");
        var rebuild = answers.Single(a => a.Status == 202).Id;
        (await Pharmacy.AuditCountAsync("FINANCE.DAILY_SUMMARY_REBUILT", rebuild)).Should().Be(1);
        await Pharmacy.ExecuteAsync("UPDATE finance.daily_summary_rebuilds SET status = 'Running' WHERE id = @id", ("id", rebuild)); // as after a restart
        await RunAsync();

        var done = (await Pharmacy.Owner.GetAsync(Projections()))["rebuild"];
        (done.GetProperty("status").GetString(), done.GetProperty("changedDays").GetInt32()).Should().Be(("Completed", 1));
        Numbers(await RowAsync("2026-11-09"), "expenses").Should().Equal(150);
        (await AskAsync(period)).Status.Should().Be(202, "the first one is finished");
        await RunAsync();
    }

    [Fact] // US-09-02-AC7, TS-09-016; the branch of another organization: OtherOrganizationTests
    public async Task Only_the_owner_calculates_again()
    {
        Pharmacy.Factory.Clock.Now = null;
        var accountant = await Pharmacy.UserAsync(SystemRoles.Accountant);
        Pharmacy.SetClock("2026-11-10T10:00:00");
        foreach (var user in new[] { day.Manager, accountant })
        {
            (await user.PostAsync(Projections() + "/rebuild", new { from = "2026-11-09", to = "2026-11-09" }, key: CashDrawer.NewKey())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            (await user.GetAsync(Projections())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        }
    }
}

/// <summary>Stored figures and documents agree for random days (RC-08), and the rules between the figures hold.</summary>
public sealed class DailySummaryAgreementTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    [Fact] // US-09-02-AC4, TS-09-013, SAC-09-02, SAC-09-04 (small: 60 operations; the volume of 10,000 sales belongs to the performance tests, D-16)
    public async Task Stored_and_calculated_figures_agree_after_random_work()
    {
        var random = new Random(902);
        await pharmacy.PricesIncludeTaxAsync(true);
        var drawer = await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Owner), 5000);
        var medicine = (await pharmacy.MedicineAsync(new { packSize = 1, price = new { packPrice = 11.37m }, prescriptionClass = "OTC", taxCategoryId = await pharmacy.TaxAsync(14) })).Id;
        pharmacy.SetClock("2026-02-28T10:00:00"); // the stock is there before the first sale
        var batch = await pharmacy.BatchAsync(medicine, 1000, Date("2029-01-01"), 3.3333m);
        var category = await pharmacy.Owner.PostAsync("/api/v1/expense-categories", new { nameAr = "أ", nameEn = "A" });
        var branch = $"/api/v1/branches/{pharmacy.BranchId}";
        var job = pharmacy.Factory.Services.GetServices<IBackgroundJob>().OfType<DailySummaryJob>().Single();
        for (var i = 0; i < 60; i++)
        {
            pharmacy.SetClock($"2026-03-{1 + (i / 6):00}T{8 + (i % 6):00}:00:00");
            switch (random.Next(6))
            {
                case 0:
                    (await drawer.User.PostAsync($"{branch}/expenses", new
                    {
                        expenseCategoryId = category.Id, amount = random.Next(1, 5000) / 100m, expenseDate = Date("2026-03-01").AddDays((i / 6) - random.Next(0, 1 + (i / 6))).Iso(), paymentMethod = "Cash",
                        paymentSource = random.Next(2) == 0 ? "CashDrawer" : "External", description = "Something",
                    }, key: CashDrawer.NewKey())).Status.Should().Be(201);
                    break;
                case 1:
                    var draft = Completed(await pharmacy.Owner.PostAsync($"{branch}/inventory/write-offs", new { type = "Damaged", lines = new[] { new { batchId = batch, quantity = random.Next(1, 4), note = "Broken on the shelf" } } }));
                    (await pharmacy.Owner.PostAsync($"{branch}/inventory/write-offs/{draft.Id}/submit", key: CashDrawer.NewKey())).Status.Should().Be(200);
                    break;
                default:
                    object[] lines = [Line(medicine, random.Next(1, 6), discount: Percent(random.Next(0, 3000) / 100m))];
                    var total = (await drawer.SellAsync(0, lines, []))["quote"].GetProperty("totalAmount").GetDecimal();
                    var sale = Completed(await drawer.SellAsync(total, lines, [random.Next(3) == 0 ? Card(total) : Cash(total)]));
                    if (random.Next(4) == 0)
                    {
                        (await pharmacy.Owner.VoidAsync(sale.Id)).Status.Should().Be(200);
                    }
                    else if (random.Next(3) == 0)
                    {
                        var card = sale["payments"].EnumerateArray().Any(p => p.GetProperty("method").GetString() == "Card");
                        var back = Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(1)], card ? [CardRefund(await RefundAsync(sale))] : null));
                        (await pharmacy.Owner.InspectAsync(back, random.Next(2) == 0 ? "Restocked" : "Discarded")).Status.Should().Be(200);
                    }

                    break;
            }

            if (random.Next(5) == 0) await job.RunAsync(CancellationToken.None); // sometimes in the middle, sometimes much later
        }

        async Task<decimal> RefundAsync(ApiResponse sale)
            => (await drawer.User.PostAsync(pharmacy.Url($"/{sale.Id}/return-quote"), new { lines = new[] { sale.Back(1) } }))["refunds"].EnumerateArray().Sum(r => r.GetProperty("amount").GetDecimal());

        await job.RunAsync(CancellationToken.None);
        pharmacy.SetClock("2026-03-11T03:00:00");
        await job.RunAsync(CancellationToken.None);

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM finance.daily_summary_differences")).Should().Be(0, "the nightly check finds nothing, also for RC-03 and RC-05");
        var services = pharmacy.Factory.Services;
        var where = new FiguresBranch(pharmacy.OrganizationId, pharmacy.BranchId, "Africa/Cairo");
        var (from, to) = (Date("2026-02-01"), Date("2026-03-11"));
        var calculated = await services.GetRequiredService<DailyFiguresReader>().CalculateAsync(where, from, to, CancellationToken.None);
        var stored = await services.GetRequiredService<DailySummaries>().ReadAsync(where, from, to, CancellationToken.None);
        stored.Keys.Should().BeEquivalentTo(calculated.Keys).And.HaveCountGreaterThan(8);
        foreach (var (date, figures) in stored)
        {
            figures.DifferencesTo(calculated[date].Figures).Should().BeEmpty(date.ToString(CultureInfo.InvariantCulture));
        }

        // The same as the reports show.
        const string period = "from=2026-03-01&to=2026-03-11";
        var all = DailyFigures.Sum(stored.Values);
        (await pharmacy.Owner.ReportAsync("sales/daily?" + period))["totals"].Numbers("saleCount", "netSales", "netTaxCollected", "voidedAmount").Should().Equal(all.SaleCount, all.NetSales, all.NetTaxCollected, all[DailyMetric.VoidedAmount]);
        (await pharmacy.Owner.ReportAsync("profit?" + period))["totals"].Numbers("cogs", "grossProfit").Should().Equal(all.Cogs, all.GrossProfit);
        (await pharmacy.Owner.ReportAsync("expenses?" + period))["totals"].GetProperty("amount").GetDecimal().Should().Be(all[DailyMetric.Expenses]);

        // US-09-04, US-09-06, US-09-09, US-09-11, US-09-17, US-09-21: every other report of the same period, with prices that contain tax, voids and discounts.
        string[] sales = ["grossSales", "discounts", "salesReturns", "netSales"];
        decimal?[] sold = [all[DailyMetric.GrossSales], all[DailyMetric.Discounts], all[DailyMetric.SalesReturns], all.NetSales];
        foreach (var group in new[] { "medicine", "category", "cashier", "hourOfDay" })
        {
            var analysis = await pharmacy.Owner.ReportAsync($"sales/analysis?groupBy={group}&pageSize=100&{period}");
            analysis["totals"].Numbers(sales).Should().Equal(sold, group);
            analysis["totals"].GetProperty("saleCount").GetInt32().Should().Be(all.SaleCount, group);
            sales.Select(field => analysis.Items().Sum(r => r.GetProperty(field).GetDecimal())).Should().Equal(sold.Select(v => v!.Value), group);
        }

        (await pharmacy.Owner.ReportAsync("sales/analysis?groupBy=paymentMethod&" + period))["totals"].GetProperty("net").GetDecimal().Should().Be(all.CashFlowFromSales).And.Be(all.NetSales + all.NetTaxCollected);
        var returned = (await pharmacy.Owner.ReportAsync("sales/returns?" + period))["totals"];
        returned.GetProperty("returnAmount").GetDecimal().Should().Be(all[DailyMetric.SalesReturns]);
        (returned.GetProperty("cashRefunded").GetDecimal() + returned.GetProperty("cardRefunded").GetDecimal()).Should().Be(returned.GetProperty("returnAmount").GetDecimal() + returned.GetProperty("taxReversed").GetDecimal());
        (await pharmacy.Owner.ReportAsync("tax-summary?" + period))["totals"].Numbers("taxableBase", "netTaxCollected").Should().Equal(all.NetSales, all.NetTaxCollected);
        (await pharmacy.Owner.ReportAsync("inventory/losses?" + period))["totals"].GetProperty("costValue").GetDecimal().Should().Be(all[DailyMetric.WriteOffLoss] + all[DailyMetric.ReturnLoss]);
        (await pharmacy.Owner.ReportAsync("operating-summary?" + period))["totals"].Numbers("contributionAfterExpenses", "netCashFlow").Should().Equal(all.ContributionAfterExpenses, all.NetCashFlow);
        var stockNow = (await pharmacy.Owner.ReportAsync("inventory/valuation"))["totals"].GetProperty("value").GetDecimal();
        (await pharmacy.Owner.ReportAsync("inventory/roll-forward?" + period))["totals"].GetProperty("closingValue").GetDecimal().Should().Be(stockNow, "what the ledger adds up to is what is on the shelf");
        (await pharmacy.Owner.GetAsync("/api/v1/reports/branch-comparison?" + period))["totals"].Numbers("netSales", "grossProfit", "contributionAfterExpenses", "closingInventoryValue").Should().Equal(all.NetSales, all.GrossProfit, all.ContributionAfterExpenses, stockNow);

        new[] { DailyMetric.WriteOffLoss, DailyMetric.ReturnLoss, DailyMetric.VoidCount, DailyMetric.CogsRestocked, DailyMetric.Expenses }.Should().OnlyContain(m => all[m] > 0, "the random work has all of them");
    }
}
