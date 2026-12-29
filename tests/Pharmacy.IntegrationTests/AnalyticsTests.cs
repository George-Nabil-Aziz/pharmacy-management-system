using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-09-22: ABC analysis, sales trend, slow-moving stock and the forecast of the expiry loss. Every test has a branch history of its own.</summary>
public sealed class AnalyticsTests : IAsyncLifetime
{
    private readonly TestPharmacy _pharmacy = new();
    private CashDrawer _drawer = null!;

    public async Task InitializeAsync()
    {
        await _pharmacy.InitializeAsync();
        await _pharmacy.PricesIncludeTaxAsync(false);
        _drawer = await _pharmacy.DrawerAsync(SystemRoles.Manager); // before the clock is changed, or the user could not sign in
    }

    public Task DisposeAsync() => _pharmacy.DisposeAsync();

    /// <summary>A medicine sold by the piece.</summary>
    private async Task<Guid> MedicineAsync(decimal price, int onHand = 1000, decimal cost = 1, string expiry = "2029-01-01")
    {
        var medicine = (await _pharmacy.MedicineAsync(new { tradeNameEn = CatalogData.Unique("Medicine"), packSize = 1, price = new { packPrice = price }, prescriptionClass = "OTC", taxCategoryId = await _pharmacy.TaxAsync(0) })).Id;
        if (onHand > 0) await _pharmacy.BatchAsync(medicine, onHand, Date(expiry), cost);
        return medicine;
    }

    private static Guid Medicine(JsonElement row) => row.GetProperty("medicine").GetProperty("id").GetGuid();

    [Fact] // US-09-22-AC1 (10 x 12.50 = 125.00), TS-09-111, FR-09-049, BR-G-18
    public async Task Medicines_are_ranked_and_classified_by_their_share_of_the_net_sales()
    {
        var (a, b, c, voided) = (await MedicineAsync(12.5m), await MedicineAsync(20), await MedicineAsync(5), await MedicineAsync(100));
        _pharmacy.SetClock("2026-11-09T10:00:00");
        await _drawer.SoldAsync(125, Line(a, 10));
        await _drawer.SoldAsync(20, Line(b));
        await _drawer.SoldAsync(15, Line(c, 3));
        (await _drawer.User.VoidAsync((await _drawer.SoldAsync(100, Line(voided))).Id)).Status.Should().Be(200);

        const string period = "?from=2026-11-01&to=2026-11-09";
        var report = await _pharmacy.Owner.ReportAsync("analytics/abc" + period);

        report.Items().Select(r => (Medicine(r), r.GetProperty("rank").GetInt32(), r.GetProperty("netSales").GetDecimal(), r.GetProperty("cumulativeShare").GetDecimal(), r.GetProperty("class").GetString()))
            .Should().Equal((a, 1, 125m, 78.13m, "A"), (b, 2, 20m, 90.63m, "B"), (c, 3, 15m, 100m, "C"));
        report["totals"].GetProperty("netSales").GetDecimal().Should().Be(160);
        report["totals"].GetProperty("classes").EnumerateArray().Select(x => (x.GetProperty("class").GetString(), x.GetProperty("medicineCount").GetInt32(), x.GetProperty("netSales").GetDecimal())).Should().Equal(("A", 1, 125m), ("B", 1, 20m), ("C", 1, 15m));
        // The same figures as the report of the sales, and the same as a file.
        var sales = await _pharmacy.Owner.ReportAsync("sales/analysis" + period);
        report["totals"].GetProperty("netSales").GetDecimal().Should().Be(sales["totals"].GetProperty("netSales").GetDecimal());
        report.Items().ToDictionary(Medicine, r => r.GetProperty("netSales").GetDecimal()).Should().BeEquivalentTo(sales.Items().ToDictionary(Medicine, r => r.GetProperty("netSales").GetDecimal()));
        (await _pharmacy.Owner.CsvAsync("analytics/abc" + period + "&format=csv")).Select(l => $"{l[0]} {l[6]} {l[^1]}").Should().Equal("Rank Net sales Class", "1 125.00 A", "2 20.00 B", "3 15.00 C", "Total 160.00 ");
        (await _pharmacy.Owner.ReportAsync("analytics/abc?from=2026-10-01&to=2026-10-02")).Items().Should().BeEmpty();
    }

    [Fact] // US-09-22-AC1, FR-09-049: more was returned of one medicine than sold
    public async Task Returns_do_not_push_the_best_sellers_into_class_C()
    {
        var (a, b, c) = (await MedicineAsync(90), await MedicineAsync(20), await MedicineAsync(30));
        _pharmacy.SetClock("2026-11-05T10:00:00");
        var before = await _drawer.SoldAsync(30, Line(c));
        _pharmacy.SetClock("2026-11-09T10:00:00");
        await _drawer.SoldAsync(90, Line(a));
        await _drawer.SoldAsync(20, Line(b));
        Completed(await _drawer.ReturnAsync(before.Id, [before.Back(1)]));

        var report = await _pharmacy.Owner.ReportAsync("analytics/abc?from=2026-11-09&to=2026-11-09");

        report.Items().Select(r => (Medicine(r), r.GetProperty("netSales").GetDecimal(), r.GetProperty("class").GetString())).Should().Equal((a, 90m, "B"), (b, 20m, "C"), (c, -30m, "C"));
        report.Items()[0].Numbers("share", "cumulativeShare").Should().Equal(81.82m, 81.82m);
        report.Items()[1].Numbers("share", "cumulativeShare").Should().Equal(18.18m, 100m);
        report.Items()[2].Numbers("share", "cumulativeShare").Should().OnlyContain(n => n == null);
        report["totals"].GetProperty("netSales").GetDecimal().Should().Be(80, "the total is that of the sales analysis");
    }

    [Fact] // US-09-22-AC1, FR-09-050, TS-09-111: the figures of the daily sales, a year apart
    public async Task The_trend_compares_with_the_same_dates_of_the_year_before()
    {
        var medicine = await MedicineAsync(10);
        foreach (var (at, packs) in new[] { ("2025-11-08T10:00:00", 2), ("2025-11-10T10:00:00", 50), ("2026-10-31T10:00:00", 1), ("2026-11-08T10:00:00", 3), ("2026-11-09T10:00:00", 1) })
        {
            _pharmacy.SetClock(at);
            await _drawer.SoldAsync(packs * 10, Line(medicine, packs));
        }

        const string period = "from=2026-10-31&to=2026-11-09";
        (await RowsAsync("day")).Where(r => r.Net + r.Before > 0).Should().Equal(("2026-10-31", "2026-10-31", 10m, 0m), ("2026-11-08", "2026-11-08", 30m, 20m), ("2026-11-09", "2026-11-09", 10m, 0m));
        (await RowsAsync("week")).Should().Equal(("2026-10-31", "2026-11-06", 10m, 0m), ("2026-11-07", "2026-11-09", 40m, 20m));
        (await RowsAsync("month")).Should().Equal(("2026-10-31", "2026-10-31", 10m, 0m), ("2026-11-01", "2026-11-09", 40m, 20m));
        var report = await _pharmacy.Owner.ReportAsync($"analytics/sales-trend?{period}");
        report["totals"].Numbers("netSales", "previousNetSales", "changePct").Should().Equal(50, 20, 150);
        (await _pharmacy.Owner.ReportAsync($"sales/daily?{period}"))["totals"].GetProperty("netSales").GetDecimal().Should().Be(50);

        async Task<List<(string From, string To, decimal Net, decimal Before)>> RowsAsync(string granularity)
            => [.. (await _pharmacy.Owner.ReportAsync($"analytics/sales-trend?{period}&granularity={granularity}")).Items()
                .Select(r => (r.GetProperty("from").GetString()!, r.GetProperty("to").GetString()!, r.GetProperty("netSales").GetDecimal(), r.GetProperty("previousNetSales").GetDecimal()))];
    }

    [Fact] // US-09-22-AC1, FR-09-050: stock without a sale in the last N days
    public async Task Stock_that_nobody_buys_is_found_with_its_cost()
    {
        var (sold, old, never, empty) = (await MedicineAsync(10), await MedicineAsync(10, onHand: 41, cost: 2.5m), await MedicineAsync(10, onHand: 7, cost: 3), await MedicineAsync(10, onHand: 0));
        _pharmacy.SetClock("2026-08-01T10:00:00");
        await _drawer.SoldAsync(10, Line(old));
        _pharmacy.SetClock("2026-10-29T10:00:00"); // the 90th day, today included
        await _drawer.SoldAsync(10, Line(sold));

        async Task<List<JsonElement>> At(string now, string query = "")
        {
            _pharmacy.SetClock(now);
            return (await _pharmacy.Owner.ReportAsync("analytics/slow-moving" + query)).Items();
        }

        var idle = await At("2026-10-30T10:00:00");
        idle.Select(r => (Medicine(r), r.GetProperty("onHand").GetInt64(), r.GetProperty("costValue").GetDecimal())).Should().Equal((old, 40L, 100m), (never, 7L, 21m));
        (idle[0].GetProperty("lastSaleDate").GetString(), idle[0].GetProperty("daysSinceSale").GetInt32()).Should().Be(("2026-08-01", 90));
        idle[1].GetProperty("lastSaleDate").ValueKind.Should().Be(JsonValueKind.Null);
        (await At("2026-10-29T10:00:00")).Select(Medicine).Should().Equal([never], "89 days ago is within the last 90");
        (await At("2026-10-30T10:00:00", "?slowMovingDays=91")).Select(Medicine).Should().Equal(never);
        idle.Select(Medicine).Should().NotContain(empty);
        var value = (await _pharmacy.Owner.ReportAsync("inventory/valuation?groupBy=medicine")).Items().Single(r => Medicine(r) == old);
        value.GetProperty("value").GetDecimal().Should().Be(100, "the cost is that of the stock valuation");
    }

    [Fact] // US-09-22-AC1, FR-09-050: labelled as an estimate
    public async Task The_forecast_says_what_will_probably_expire_unsold()
    {
        var (slow, fast, quarantined) = (await MedicineAsync(10, 200, 2, "2027-01-30"), await MedicineAsync(10, 200, 2, "2027-12-01"), await MedicineAsync(10, 0));
        await _pharmacy.BatchAsync(slow, 50, Date("2027-03-01"), 4);
        await _pharmacy.BatchAsync(quarantined, 9, Date("2027-02-01"), 1, quarantined: true);
        _pharmacy.SetClock("2026-10-03T10:00:00"); // the first of the 90 days
        await _drawer.SoldAsync(900, Line(slow, 90));
        await _drawer.SoldAsync(900, Line(fast, 90));
        _pharmacy.SetClock("2027-01-01T10:00:00");
        await _drawer.SoldAsync(10, Line(fast)); // today does not count
        await _pharmacy.BatchAsync(slow, 9, Date("2026-12-31"), 1); // expired

        var report = await _pharmacy.Owner.ReportAsync("analytics/expiry-forecast");

        // One a day: of the 110 that are left of the first batch, 29 days take 29. The second batch gets the 30 days after it.
        report.Items().Select(r => (Medicine(r), r.GetProperty("batch").GetProperty("expiryDate").GetString(), r.GetProperty("daysToExpiry").GetInt32(), r.GetProperty("unsoldUnits").GetInt64(), r.GetProperty("expectedLoss").GetDecimal()))
            .Should().Equal((slow, "2027-01-30", 29, 81L, 162m), (slow, "2027-03-01", 59, 20L, 80m));
        report["totals"].Numbers("unsoldUnits", "expectedLoss").Should().Equal(101, 242);
        (await _pharmacy.Owner.ReportAsync("analytics/expiry-forecast?days=30")).Items().Should().ContainSingle();
        (await _pharmacy.Owner.CsvAsync("analytics/expiry-forecast?format=csv"))[^1][0].Should().StartWith("An estimate");

        // Within the time in which nothing is sold any more, everything is lost, and the second batch gets the sales of all its days.
        await _pharmacy.SetAsync("/api/v1/settings/organization", "DoNotSellWindowDays", 30);
        (await _pharmacy.Owner.ReportAsync("analytics/expiry-forecast"))["totals"].Numbers("unsoldUnits", "expectedLoss").Should().Equal(110, 220);
    }

    [Fact] // US-09-22-AC2, TS-09-112, VR-09-029
    public async Task Wrong_parameters_are_refused()
    {
        foreach (var (report, field, code) in new[]
        {
            ("analytics/abc", "from", "REPORTS.INVALID_DATE_RANGE"), ("analytics/abc?from=2026-11-02&to=2026-11-01", "from", "REPORTS.INVALID_DATE_RANGE"),
            ("analytics/sales-trend?from=0001-01-01&to=0001-01-02", "from", "REPORTS.INVALID_DATE_RANGE"), ("sales/daily?from=1999-12-31&to=2000-01-01", "from", "REPORTS.INVALID_DATE_RANGE"),
            ("analytics/sales-trend?preset=Today&granularity=year", "granularity", "REPORTS.INVALID_ANALYTICS_PARAMETER"),
            ("analytics/slow-moving?slowMovingDays=29", "slowMovingDays", "REPORTS.INVALID_ANALYTICS_PARAMETER"), ("analytics/slow-moving?slowMovingDays=366", "slowMovingDays", "REPORTS.INVALID_ANALYTICS_PARAMETER"),
            ("analytics/expiry-forecast?days=0", "days", "REPORTS.INVALID_EXPIRY_WINDOW"),
        })
        {
            (await _pharmacy.Owner.GetAsync(_pharmacy.ReportUrl(report))).FieldError(field).Should().Be(code, report);
        }

        (await _pharmacy.Owner.GetAsync(_pharmacy.ReportUrl("analytics/abc?from=2024-01-01&to=2025-06-01"))).Code.Should().Be("REPORTS.RANGE_REQUIRES_EXPORT");
        var export = await _pharmacy.Owner.PostAsync("/api/v1/report-exports", new { reportType = "analytics/abc", branchId = _pharmacy.BranchId, format = "csv", parameters = new { from = "2024-01-01", to = "2025-06-01" } });
        export.Status.Should().Be(202, export.Text);
        var tooOld = await _pharmacy.Owner.PostAsync("/api/v1/report-exports", new { reportType = "analytics/sales-trend", branchId = _pharmacy.BranchId, format = "csv", parameters = new { from = "0001-01-01", to = "0001-01-02" } });
        tooOld.FieldError("from").Should().Be("REPORTS.INVALID_DATE_RANGE", "it is refused before it is queued");
    }

    [Fact] // US-09-22-AC3, TS-09-113: costs only for who may read them
    public async Task Each_analysis_needs_its_permission_and_the_branch()
    {
        var (sales, stock, manager) = (await _pharmacy.CustomUserAsync("reports.sales.read"), await _pharmacy.CustomUserAsync("reports.inventory.read"), await _pharmacy.UserAsync(SystemRoles.Manager));
        foreach (var (report, allowed) in new[] { ("analytics/abc?preset=Today", manager), ("analytics/sales-trend?preset=Today", manager), ("analytics/slow-moving", stock), ("analytics/expiry-forecast", stock) })
        {
            (await sales.GetAsync(_pharmacy.ReportUrl(report))).Code.Should().Be("IDENTITY.PERMISSION_DENIED", report);
            (await allowed.GetAsync(_pharmacy.ReportUrl(report))).Status.Should().Be(200, report);
            (await manager.GetAsync(_pharmacy.ReportUrl(report, _pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED", report);
        }

        (await stock.GetAsync(_pharmacy.ReportUrl("analytics/abc?preset=Today"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }
}
