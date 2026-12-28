using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// The worked example of SPEC-09 §6.3, made through the API on 2026-11-09.
/// </summary>
public sealed class ReferenceDay : IAsyncLifetime
{
    public TestPharmacy Pharmacy { get; } = new();

    public TestUser Manager { get; private set; } = null!;

    /// <summary>CS1 of the cashier C1.</summary>
    public CashDrawer Drawer { get; private set; } = null!;

    public Guid A { get; private set; }

    public Guid B { get; private set; }

    public decimal OpeningValuation { get; private set; }

    public async Task InitializeAsync()
    {
        await Pharmacy.InitializeAsync();
        await Pharmacy.PricesIncludeTaxAsync(false);
        Manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        var (c1, yesterday) = (await Pharmacy.UserAsync(SystemRoles.Cashier), await Pharmacy.UserAsync(SystemRoles.Cashier));
        // Whoever pays from the own drawer also needs the permissions of expenses.
        await Pharmacy.ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) VALUES (@o, @u, @r)", ("o", Pharmacy.OrganizationId), ("u", c1.Id), ("r", await Pharmacy.RoleIdAsync(SystemRoles.Accountant)));
        Pharmacy.SetClock("2026-11-07T10:00:00"); // the stock is there before the first sale
        A = await MedicineAsync("A", 50, 0);
        B = await MedicineAsync("B", 25, 14);
        var c = await MedicineAsync("C", 20, 0);
        var batch = await Pharmacy.BatchAsync(A, 200, Date("2029-01-01"), 35);
        await Pharmacy.BatchAsync(B, 200, Date("2029-01-01"), 15);

        Pharmacy.SetClock("2026-11-08T10:00:00");
        var s0 = await (await CashDrawer.OpenAsync(yesterday)).SoldAsync(100, Line(A, 2));

        Pharmacy.SetClock("2026-11-09T08:00:00");
        OpeningValuation = await ValuationAsync();
        Drawer = await CashDrawer.OpenAsync(c1, 500);
        await Drawer.SoldAsync(480, Line(A, 10, discount: new { type = "Amount", value = 20 })); // E1
        Completed(await Drawer.SellAsync(114, [Line(B, 4)], [Card(114)])); // E2
        var s3 = await Drawer.SoldAsync(50, Line(A)); // E3
        Ok(await Manager.VoidAsync(s3.Id));
        var r1 = Completed(await Drawer.ReturnAsync(s0.Id, [s0.Back(2)])); // E4
        Ok(await Manager.InspectAsync(r1, "Restocked"));
        var inventory = $"/api/v1/branches/{Pharmacy.BranchId}";
        var category = Completed(await Manager.PostAsync("/api/v1/expense-categories", new { nameAr = "كهرباء", nameEn = "Electricity" })).Id; // E5
        Completed(await c1.PostAsync($"{inventory}/expenses",
            new { expenseCategoryId = category, amount = 150, expenseDate = "2026-11-09", paymentMethod = "Cash", paymentSource = "CashDrawer", description = "Electricity" }, key: CashDrawer.NewKey()));
        var writeOff = Completed(await Pharmacy.Owner.PostAsync($"{inventory}/inventory/write-offs", new { type = "Damaged", lines = new[] { new { batchId = batch, quantity = 1, note = "Broken on the shelf" } } })); // E6
        Ok(await Pharmacy.Owner.PostAsync($"{inventory}/inventory/write-offs/{writeOff.Id}/submit", key: CashDrawer.NewKey()))["status"].GetString().Should().Be("Posted");
        var supplier = Completed(await Pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = "Supplier" })).Id; // E7
        var receipt = Completed(await Pharmacy.Owner.PostAsync($"{inventory}/goods-receipts", new
        {
            supplierId = supplier, supplierDeliveryNoteNumber = "DN-1", supplierDeliveryDate = "2026-11-09",
            lines = new[] { new { medicineId = c, batchNumber = "C1", expiryDate = "2029-01-01", paidPacks = 20, bonusPacks = 0, unitCostPerPack = 12m, discountPercent = 0m } },
        }));
        Ok(await Pharmacy.Owner.PostAsync($"{inventory}/goods-receipts/{receipt.Id}/post", key: CashDrawer.NewKey()));
        Completed(await Pharmacy.Owner.PostAsync(Pharmacy.PaymentsUrl(), new { supplierId = supplier, paymentDate = "2026-11-09", method = "BankTransfer", amount = 1000, bankReference = "TR-1" }, key: CashDrawer.NewKey())); // E8
        Pharmacy.SetClock("2026-11-09T16:00:00");
        Ok(await Drawer.CloseAsync(725)); // E9
        Pharmacy.SetClock("2026-11-10T10:00:00");
    }

    public Task DisposeAsync() => Pharmacy.DisposeAsync();

    public async Task<decimal> ValuationAsync() => (await Pharmacy.Owner.ReportAsync("inventory/valuation"))["totals"].GetProperty("value").GetDecimal();

    private async Task<Guid> MedicineAsync(string name, decimal price, decimal taxRate)
        => (await Pharmacy.MedicineAsync(new { tradeNameEn = CatalogData.Unique(name), packSize = 1, price = new { packPrice = price }, prescriptionClass = "OTC", taxCategoryId = await Pharmacy.TaxAsync(taxRate) })).Id;

    private static ApiResponse Ok(ApiResponse answer)
    {
        answer.Status.Should().Be(200, answer.Text);
        return answer;
    }
}

/// <summary>The figures of the worked example (SAC-09-01), calculated by hand in SPEC-09 §6.3.</summary>
public sealed class ReferenceDayTests(ReferenceDay day) : IClassFixture<ReferenceDay>
{
    private const string Day = "from=2026-11-09&to=2026-11-09";
    private const string Period = "from=2026-11-08&to=2026-11-10";

    [Fact]
    public async Task The_documents_of_the_day_agree_with_each_other()
    {
        await day.Pharmacy.AssertSalesAsync();
        await day.Pharmacy.AssertLedgerAsync();
    }

    [Fact] // US-09-03-AC1, AC2, AC3, TS-09-017, TS-09-018, FR-09-006, FR-09-011, FR-09-012
    public async Task Daily_sales()
    {
        var daily = await day.Manager.ReportAsync("sales/daily?" + Period);
        var rows = daily.Items();
        rows.Select(r => r.GetProperty("businessDate").GetString()).Should().Equal("2026-11-08", "2026-11-09", "2026-11-10");
        rows[0].Numbers(Daily).Should().Equal(1, 100, 0, 0, 100, 0, 0, 0, 100);
        rows[1].Numbers(Daily).Should().Equal(2, 600, 20, 100, 480, 14, 1, 50, 290);
        rows[2].Numbers(Daily).Should().Equal(0, 0, 0, 0, 0, 0, 0, 0, null);
        daily["totals"].Numbers(Daily).Should().Equal(3, 700, 20, 100, 580, 14, 1, 50, 226.67m);
        rows[0].Method("Cash").Concat(rows[0].Method("Card")).Should().Equal(100, 0, 0, 0);
        rows[1].Method("Cash").Concat(rows[1].Method("Card")).Should().Equal(480, 100, 114, 0);
        daily["totals"].Method("Cash").Concat(daily["totals"].Method("Card")).Should().Equal(580, 100, 114, 0);
        (daily["totals"].TryGetProperty("businessDate", out _), daily["totalCount"].GetInt32()).Should().Be((false, 3));

        (await day.Manager.ReportAsync("sales/daily?" + Day)).Items().Should().ContainSingle().Which.Numbers(Daily).Should().Equal(2, 600, 20, 100, 480, 14, 1, 50, 290);
    }

    [Fact] // FR-09-040, FR-09-041
    public async Task Daily_sales_as_a_file()
    {
        var csv = await day.Manager.CsvAsync("sales/daily?" + Period + "&format=csv&page=2&pageSize=1");
        csv.Select(l => string.Join(',', l)).Should().Equal(
            "Business date,Sales,Gross sales,Discounts,Returns,Net sales,Net tax collected,Cash received,Cash refunded,Card received,Card refunded,Average basket,Voided sales,Voided amount",
            "2026-11-08,1,100.00,0.00,0.00,100.00,0.00,100.00,0.00,0.00,0.00,100.00,0,0.00",
            "2026-11-09,2,600.00,20.00,100.00,480.00,14.00,480.00,100.00,114.00,0.00,290.00,1,50.00",
            "2026-11-10,0,0.00,0.00,0.00,0.00,0.00,0.00,0.00,0.00,0.00,,0,0.00",
            "Total,3,700.00,20.00,100.00,580.00,14.00,580.00,100.00,114.00,0.00,226.67,1,50.00");
        (await day.Manager.CsvAsync("sales/daily?" + Period + "&format=csv&lang=ar"))[0][5].Should().Be("صافي المبيعات");
    }

    [Fact] // US-09-05-AC1, AC2, TS-09-031, TS-09-032, FR-09-015, FR-09-016
    public async Task Gross_profit()
    {
        var byDay = await day.Manager.ReportAsync("profit?groupBy=day&" + Day);
        byDay.Items().Should().ContainSingle().Which.Numbers(Profit).Should().Equal(480, 410, 70, 340, 140, 29.17m);

        var byMedicine = await day.Manager.ReportAsync("profit?groupBy=medicine&" + Day);
        byMedicine.Items().Select(r => r.GetProperty("medicine").GetProperty("id").GetGuid()).Should().Equal(day.A, day.B);
        byMedicine.Items()[0].Numbers(Profit).Should().Equal(380, 350, 70, 280, 100, 26.32m);
        byMedicine.Items()[1].Numbers(Profit).Should().Equal(100, 60, 0, 60, 40, 40);
        byMedicine["totals"].Numbers(Profit).Should().Equal(480, 410, 70, 340, 140, 29.17m);

        var period = await day.Manager.ReportAsync("profit?" + Period);
        period.Items()[2].Numbers(Profit).Should().Equal(0, 0, 0, 0, 0, null);
        period["totals"].Numbers(Profit).Should().Equal(580, 480, 70, 410, 170, 29.31m);
    }

    [Fact] // US-09-07-AC1, TS-09-044, US-09-15-AC1
    public async Task Z_report()
    {
        var z = await day.Manager.ReportAsync($"cash-sessions/{day.Drawer.Id}");
        (z["type"].GetString(), z["final"].GetBoolean()).Should().Be(("Z", true));
        z.Body.Numbers("openingFloat", "cashSales", "cashVoids", "cashRefunds", "cashIn", "cashOut", "expensePayouts", "expectedCash").Should().Equal(500, 530, 50, 100, 0, 0, 150, 730);
        z["session"].GetProperty("closing").Numbers("expectedCash", "countedCash", "variance").Should().Equal(730, 725, -5);
        var sales = z["sales"];
        sales.Numbers("saleCount", "voidCount", "voidAmount", "returnCount", "returnTotalAmount", "netSalesAmount").Should().Equal(2, 1, 50, 1, 100, 480);
        sales.GetProperty("payments").EnumerateArray().Single(p => p.GetProperty("method").GetString() == "Card").Numbers("received", "voided", "refunded").Should().Equal(114, 0, 0);

        var row = (await day.Manager.ReportAsync("cash-reconciliation?nonZeroOnly=true&" + Day)).Items().Should().ContainSingle().Subject;
        row.Numbers("expectedCash", "countedCash", "variance").Should().Equal(730, 725, -5);
    }

    [Fact] // SAC-09-01, RC-04: 10,000.00 - 135.00 = 9,865.00
    public async Task Inventory_valuation()
        => (await day.ValuationAsync()).Should().Be(day.OpeningValuation - 135);
}
