using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The sales figures of the X- and Z-report (US-06-10-AC5). Its cash figures: CashSessionClosingTests.</summary>
public sealed class CashSessionReportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    public Task InitializeAsync() => pharmacy.PricesIncludeTaxAsync(false);

    public Task DisposeAsync() => pharmacy.AssertSalesAsync();

    [Fact] // US-06-10-AC5, TS-06-056
    public async Task The_report_agrees_with_the_sales_and_with_the_cash_ledger()
    {
        var (manager, drawer, other) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.DrawerAsync(), await pharmacy.DrawerAsync());
        var (taxed, free) = (await pharmacy.InStockAsync(1000, taxCategoryId: await pharmacy.TaxAsync(14)), await pharmacy.InStockAsync(1000, taxCategoryId: await pharmacy.TaxAsync(0)));
        await drawer.SoldAsync(21.4m, Line(taxed), Line(free));
        Completed(await drawer.SellAsync(29.5m, [Line(free, 2), Line(free, discount: Percent(5))], [Card(9.5m), Cash(20)]));
        await other.SoldAsync(10, Line(free));

        var x = await manager.GetAsync($"{drawer.Url}/report");
        (await drawer.CloseAsync(41.4m)).Status.Should().Be(200);
        var z = await drawer.User.GetAsync($"{drawer.Url}/report");

        foreach (var report in new[] { x, z })
        {
            var sales = report["sales"];
            decimal Figure(string name) => sales.GetProperty(name).GetDecimal();
            (Figure("saleCount"), Figure("grossAmount"), Figure("discountAmount"), Figure("netAmount"), Figure("taxAmount"), Figure("totalAmount")).Should().Be((2, 50, 0.5m, 49.5m, 1.4m, 50.9m));
            sales.GetProperty("taxes").EnumerateArray().Select(t => (t.GetProperty("ratePercent").GetDecimal(), t.GetProperty("netAmount").GetDecimal(), t.GetProperty("taxAmount").GetDecimal()))
                .Should().Equal((14, 10, 1.4m), (0, 39.5m, 0));
            sales.GetProperty("payments").EnumerateArray().Select(p => (p.GetProperty("method").GetString(), p.GetProperty("received").GetDecimal())).Should().Equal(("Cash", 41.4m), ("Card", 9.5m));
            report["cashSales"].GetDecimal().Should().Be(41.4m, "the ledger has the same cash");
        }
    }

    [Fact] // US-06-10 edge case
    public async Task A_session_without_sales_shows_zeros()
    {
        var drawer = await pharmacy.DrawerAsync();
        await drawer.CloseAsync(0);

        var sales = (await drawer.User.GetAsync($"{drawer.Url}/report"))["sales"];

        (sales.GetProperty("saleCount").GetInt32(), sales.GetProperty("totalAmount").GetDecimal(), sales.GetProperty("payments").GetArrayLength()).Should().Be((0, 0, 0));
    }
}
