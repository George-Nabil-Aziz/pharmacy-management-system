using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.IntegrationTests;

/// <summary>Value of the present stock and stock near its expiry (US-09-08, US-09-10). Each test has its own branch or medicine.</summary>
public sealed class StockReportTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private static readonly string[] Classes = ["sellable", "doNotSellWindow", "expired", "quarantined"];

    [Fact] // US-09-08-AC1, AC2, AC3, AC4, TS-09-052, TS-09-054, TS-09-055, TS-09-056
    public async Task The_stock_is_valued_by_batch_and_class()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        await Pharmacy.SetAsync($"/api/v1/branches/{Pharmacy.BranchId}/settings", "DoNotSellWindowDays", 30);
        var analgesics = await Pharmacy.CategoryAsync(CatalogData.Unique("Analgesics"));
        var a = (await Pharmacy.MedicineAsync(new { tradeNameEn = CatalogData.Unique("A"), categoryId = analgesics })).Id;
        var b = (await Pharmacy.MedicineAsync(new { tradeNameEn = CatalogData.Unique("B") })).Id;
        var b1 = await Pharmacy.BatchAsync(a, 100, today.AddDays(233), 35, reserved: 30);
        var b2 = await Pharmacy.BatchAsync(b, 10, today.AddDays(-4), 12.5m);
        var b3 = await Pharmacy.BatchAsync(b, 20, today.AddDays(84), 8.25m, quarantined: true);
        var b4 = await Pharmacy.BatchAsync(a, 4, today.AddDays(16), 15);
        await Pharmacy.BatchAsync(b, 0, today.AddDays(200), 99);

        var report = await Pharmacy.Owner.ReportAsync("inventory/valuation");
        report.Items().Select(r => (r.GetProperty("batch").GetProperty("id").GetGuid(), r.GetProperty("batch").GetProperty("class").GetString(), r.GetProperty("value").GetDecimal()))
            .Should().Equal((b4, "DoNotSellWindow", 60), (b1, "Sellable", 3500), (b2, "Expired", 125), (b3, "Quarantined", 165));
        report.Items()[1].Numbers("onHand", "reserved", "value").Should().Equal(100, 30, 3500);
        report["totals"].Numbers("onHand", "reserved", "value").Should().Equal(134, 30, 3850);
        report["totals"].GetProperty("classes").Numbers(Classes).Should().Equal(3500, 60, 125, 165);
        report["meta"].TryGetProperty("from", out _).Should().BeFalse();

        (await Pharmacy.Owner.ReportAsync("inventory/valuation?class=Expired"))["totals"].Numbers("onHand", "value").Should().Equal(10, 125);
        var csv = await Pharmacy.Owner.CsvAsync("inventory/valuation?format=csv&sort=-value");
        csv[1].Skip(6).Should().Equal("35.0000", "100", "30", "3500.00");
        csv.Skip(5).Select(l => (l[0], l[^1])).Should().Equal(("Sellable", "3500.00"), ("Too close to expiry to sell", "60.00"), ("Expired", "125.00"), ("Quarantined", "165.00"), ("Total", "3850.00"));

        for (var i = 0; i < 2; i++) await Pharmacy.BatchAsync(b, 3, today.AddDays(200), 0.3333m);
        var byMedicine = await Pharmacy.Owner.ReportAsync("inventory/valuation?groupBy=medicine");
        byMedicine.Items().Select(r => r.GetProperty("medicine").GetProperty("id").GetGuid()).Should().Equal(a, b);
        byMedicine.Items()[0].Numbers("onHand", "value").Should().Equal(104, 3560);
        byMedicine.Items()[0].GetProperty("classes").Numbers(Classes).Should().Equal(3500, 60, 0, 0);
        byMedicine["totals"].GetProperty("value").GetDecimal().Should().Be(3852, "3 x 0.3333 is 1.00 for each of the two batches");
        var direct = await Pharmacy.ScalarAsync<decimal>("SELECT sum(round(l.on_hand * b.unit_cost, 2)) FROM inventory.batch_balances l JOIN inventory.batches b ON b.id = l.batch_id WHERE b.branch_id = @b", ("b", Pharmacy.BranchId));
        var ledger = await Pharmacy.Factory.Services.GetRequiredService<IInventoryValuation>().GetAsOfAsync(Pharmacy.OrganizationId, Pharmacy.BranchId, DateTimeOffset.UtcNow.AddMinutes(1), CancellationToken.None);
        (direct, ledger.Sum(m => m.Value)).Should().Be((3852m, 3852m), "balances and ledger give the same value");

        var byCategory = await Pharmacy.Owner.ReportAsync("inventory/valuation?groupBy=category&sort=-value");
        (byCategory.Items()[0].GetProperty("category").GetProperty("id").GetGuid(), byCategory.Items()[0].GetProperty("value").GetDecimal()).Should().Be((analgesics, 3560m));
        byCategory["totals"].GetProperty("value").GetDecimal().Should().Be(3852);
    }

    [Fact] // US-09-08-AC5, TS-09-057, US-09-10-AC2, AC3, TS-09-064, TS-09-065; US-09-08-AC6 without the second organization (D-03)
    public async Task Wrong_requests_are_refused()
    {
        var (cashier, manager) = (await Pharmacy.UserAsync(SystemRoles.Cashier), await Pharmacy.UserAsync(SystemRoles.Manager));
        foreach (var report in new[] { "inventory/valuation", "inventory/near-expiry" })
        {
            (await cashier.GetAsync(Pharmacy.ReportUrl(report))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            (await manager.GetAsync(Pharmacy.ReportUrl(report, Pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        }

        (await Pharmacy.Owner.GetAsync(Pharmacy.ReportUrl("inventory/valuation?groupBy=day"))).FieldError("groupBy").Should().Be("REPORTS.INVALID_GROUP_BY");
        (await Pharmacy.Owner.GetAsync(Pharmacy.ReportUrl("inventory/valuation?class=Broken"))).FieldError("class").Should().Be("COMMON.VALUE_INVALID");
        foreach (var days in new[] { 0, 731 })
        {
            (await Pharmacy.Owner.GetAsync(Pharmacy.ReportUrl($"inventory/near-expiry?days={days}"))).FieldError("days").Should().Be("REPORTS.INVALID_EXPIRY_WINDOW");
        }
    }

    [Fact] // US-09-10-AC1, TS-09-063, FR-09-028
    public async Task Stock_near_its_expiry_and_expired_stock_are_listed_apart()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var branch = Pharmacy.OtherBranchId;
        var medicine = (await Pharmacy.MedicineAsync(new { packSize = 10, price = new { packPrice = 20 } })).Id;
        await BatchAsync(5, -10, 2);
        await BatchAsync(3, 0, 0.3333m); // expires today, so it has expired
        await BatchAsync(5, 1, 1, price: 30); // has its own price
        await BatchAsync(10, 90, 12.5m);
        await BatchAsync(7, 91, 1);
        await BatchAsync(0, 20, 1);

        var report = await Pharmacy.Owner.ReportAsync("inventory/near-expiry", branch);
        report.Items().Select(r => (r.GetProperty("section").GetString(), r.GetProperty("daysToExpiry").GetInt32(), r.GetProperty("costValue").GetDecimal(), r.GetProperty("retailValue").GetDecimal()))
            .Should().Equal(("Expired", -10, 10, 10), ("Expired", 0, 1, 6), ("NearExpiry", 1, 5, 15), ("NearExpiry", 90, 125, 20));
        report["totals"].GetProperty("expired").Numbers("onHand", "costValue", "retailValue").Should().Equal(8, 11, 16);
        report["totals"].GetProperty("nearExpiry").Numbers("onHand", "costValue", "retailValue").Should().Equal(15, 130, 35);

        (await Pharmacy.Owner.ReportAsync("inventory/near-expiry?days=91", branch))["totals"].GetProperty("nearExpiry").Numbers("onHand").Should().Equal(22);
        (await Pharmacy.Owner.ReportAsync("inventory/near-expiry?days=1", branch))["totals"].GetProperty("nearExpiry").Numbers("onHand").Should().Equal(5);
        var csv = await Pharmacy.Owner.CsvAsync("inventory/near-expiry?format=csv", branch);
        csv[^2].Should().Equal("Total expired", "", "", "", "", "", "", "", "8", "11.00", "16.00");
        csv[^1].Should().Equal("Total near expiry", "", "", "", "", "", "", "", "15", "130.00", "35.00");

        Task BatchAsync(int onHand, int days, decimal cost, decimal? price = null) => Pharmacy.BatchAsync(medicine, onHand, today.AddDays(days), cost, branch: branch, price: price);
    }
}

/// <summary>US-09-18: the largest file.</summary>
public sealed class ReportFileLimitTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    [Fact] // US-09-18-AC2, FR-09-040, FR-09-042
    public async Task A_file_has_at_most_5000_rows()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        await AddBatchesAsync(5000);
        (await pharmacy.Owner.CsvAsync("inventory/valuation?format=csv")).Should().HaveCount(1 + 5000 + 5);

        await AddBatchesAsync(1);
        var refused = await pharmacy.Owner.GetAsync(pharmacy.ReportUrl("inventory/valuation?format=csv"));

        (refused.Status, refused.Code).Should().Be((422, "REPORTS.RANGE_REQUIRES_EXPORT"));
        (await pharmacy.Owner.ReportAsync("inventory/valuation"))["totalCount"].GetInt32().Should().Be(5001, "pages have no limit");
        (await pharmacy.ScalarAsync<string>("SELECT string_agg((after_json ->> 'rowCount') || ' ' || (after_json ->> 'outcome'), ', ' ORDER BY id) FROM platform.audit_logs WHERE action = 'FINANCE.REPORT_EXPORTED'"))
            .Should().Be("5000 Completed, 5001 TooManyRows");

        Task AddBatchesAsync(int count) => pharmacy.ExecuteAsync("""
            WITH added AS (
                INSERT INTO inventory.batches (id, organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, status, created_at, created_by)
                SELECT gen_random_uuid(), @o, @b, @m, 'L' || @count || '-' || n, current_date + 400, 1, 'Active', now(), @u FROM generate_series(1, @count) AS n RETURNING *)
            INSERT INTO inventory.batch_balances (batch_id, organization_id, branch_id, medicine_id, on_hand, last_movement_sequence, updated_at)
            SELECT id, organization_id, branch_id, medicine_id, 5, 0, now() FROM added
            """, ("o", pharmacy.OrganizationId), ("b", pharmacy.BranchId), ("m", medicine), ("u", pharmacy.OwnerId), ("count", count));
    }
}
