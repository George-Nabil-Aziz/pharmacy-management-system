using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Sales.Domain;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>X- and Z-report among the reports, and the reconciliation of cash sessions (US-09-07). US-09-07-AC1 with the worked example: ReferenceDayTests.</summary>
public sealed class CashReportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    public Task InitializeAsync() => pharmacy.PricesIncludeTaxAsync(false);

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private static string Report(CashDrawer drawer) => $"cash-sessions/{drawer.Id}";

    [Fact] // US-09-07-AC2, TS-09-045, TS-09-046 (without payouts, which come with US-09-15)
    public async Task A_z_report_never_changes_and_agrees_with_the_ledger()
    {
        var random = new Random(907);
        var (manager, other) = (await pharmacy.UserAsync(SystemRoles.Manager), await pharmacy.DrawerAsync());
        var medicine = await pharmacy.InStockAsync(1000);
        for (var round = 0; round < 5; round++)
        {
            var drawer = await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Cashier), 500);
            await drawer.SoldAsync(20, Line(medicine, 2));
            for (var i = 0; i < 10; i++)
            {
                var amount = random.Next(1, 3000) / 100m;
                var done = random.Next(5) switch
                {
                    0 => (await drawer.MoveAsync(manager, "CashIn", amount)).Status == 201,
                    1 => (await drawer.MoveAsync(manager, "CashOut", amount)).Status == 201,
                    2 => (await drawer.SellAsync(amount, CashMovementType.SaleVoid)).IsSuccess,
                    3 => (await drawer.SellAsync(amount, CashMovementType.RefundCash)).IsSuccess,
                    _ => (await drawer.SellAsync(amount)).IsSuccess,
                };
                done.Should().BeTrue();
            }

            var expected = await drawer.LedgerSumAsync();
            (await drawer.CloseAsync(expected)).Status.Should().Be(200);
            var first = await manager.ReportAsync(Report(drawer));
            var n = first.Body.Numbers("openingFloat", "cashSales", "cashIn", "cashVoids", "cashRefunds", "cashOut", "expectedCash");
            (first["type"].GetString(), first["final"].GetBoolean(), n[6]).Should().Be(("Z", true, expected));
            (n[0] + n[1] + n[2] - n[3] - n[4] - n[5]).Should().Be(expected, "opening float plus the signed movements (RC-06)");

            pharmacy.Factory.Clock.Now = DateTimeOffset.UtcNow.AddHours(24);
            await other.SoldAsync(10, Line(medicine));
            (await manager.ReportAsync(Report(drawer))).Text.Should().Be(first.Text);
            (await drawer.User.ReportAsync(Report(drawer))).Text.Should().Be(first.Text, "a cashier reads the report of the own closed session");
            pharmacy.Factory.Clock.Now = null;
        }
    }

    [Fact] // US-09-07-AC3, TS-09-047: the count is blind for the owner of the session (SPEC-06 §11)
    public async Task An_open_session_gives_an_x_report_to_others_only()
    {
        var drawer = await CashDrawer.OpenAsync(await pharmacy.UserAsync(SystemRoles.Cashier), 300);
        await drawer.SoldAsync(120, Line(await pharmacy.InStockAsync(100, packSize: 1, packPrice: 120)));

        foreach (var role in new[] { SystemRoles.Manager, SystemRoles.Accountant })
        {
            var report = await (await pharmacy.UserAsync(role)).ReportAsync(Report(drawer));
            (report["type"].GetString(), report["final"].GetBoolean(), report["expectedCash"].GetDecimal()).Should().Be(("X", false, 420m), role);
            report.Text.Should().NotContainAny("countedCash", "variance", "closing");
        }

        var own = await drawer.User.GetAsync(pharmacy.ReportUrl(Report(drawer)));
        (own.Status, own.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        own.Text.Should().NotContain("420");
    }

    [Fact] // US-09-07-AC4, AC7, TS-09-048, TS-09-051; US-09-07-AC6 without the second organization (D-03)
    public async Task Other_sessions_need_a_permission()
    {
        var drawer = await pharmacy.DrawerAsync();
        await drawer.CloseAsync(0);
        foreach (var role in new[] { SystemRoles.Cashier, SystemRoles.Inventory })
        {
            var refused = await (await pharmacy.UserAsync(role)).GetAsync(pharmacy.ReportUrl(Report(drawer)));
            (refused.Status, refused.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), role);
        }

        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        (await manager.GetAsync(pharmacy.ReportUrl(Report(drawer), pharmacy.OtherBranchId))).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        var missing = await manager.GetAsync(pharmacy.ReportUrl($"cash-sessions/{Guid.NewGuid()}"));
        (missing.Status, missing.Code).Should().Be((404, "REPORTS.CASH_SESSION_NOT_FOUND"));
        (await pharmacy.Owner.GetAsync(pharmacy.ReportUrl(Report(drawer), pharmacy.OtherBranchId))).Code.Should().Be("REPORTS.CASH_SESSION_NOT_FOUND", "the session is of another branch");
    }

    [Fact] // US-09-07-AC5, TS-09-049, and the edge case of a session over midnight
    public async Task Differences_are_listed_for_the_day_of_closing()
    {
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        List<TestUser> cashiers = [];
        for (var i = 0; i < 4; i++) cashiers.Add(await pharmacy.UserAsync(SystemRoles.Cashier));
        pharmacy.SetClock("2026-11-08T20:00:00"); // 22:00 in Cairo
        var night = await CashDrawer.OpenAsync(cashiers[3], 100);
        pharmacy.SetClock("2026-11-09T08:00:00");
        var (short5, over2, exact) = (await CashDrawer.OpenAsync(cashiers[0], 730), await CashDrawer.OpenAsync(cashiers[1], 1000), await CashDrawer.OpenAsync(cashiers[2], 50));
        pharmacy.SetClock("2026-11-09T14:00:00");
        (await over2.CloseAsync(1002)).Status.Should().Be(200);
        pharmacy.SetClock("2026-11-09T15:00:00");
        (await exact.CloseAsync(10)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        (await exact.CloseAsync(50)).Status.Should().Be(200);
        pharmacy.SetClock("2026-11-09T16:00:00");
        (await short5.CloseAsync(700)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        (await short5.CloseAsync(710)).Code.Should().Be("SALES.VARIANCE_REASON_REQUIRED");
        (await short5.CloseAsync(725)).Status.Should().Be(200);
        pharmacy.SetClock("2026-11-09T22:30:00"); // 00:30 in Cairo, the next day
        await night.CloseAsync(100);

        const string day = "cash-reconciliation?from=2026-11-09&to=2026-11-09";
        var differences = await accountant.ReportAsync(day + "&nonZeroOnly=true&sort=-absVariance");
        Ids(differences).Should().Equal([short5.Id, over2.Id, exact.Id], "a refused count can hide a difference, so its session is listed too");
        differences.Items()[0].Numbers("expectedCash", "countedCash", "variance").Should().Equal(730, 725, -5);
        differences.Items().Select(r => r.GetProperty("session").GetProperty("refusedCounts").GetInt32()).Should().Equal([2, 0, 1], "US-06-10-AC8");
        Ids(await accountant.ReportAsync(day + "&sort=-refusedCounts"))[0].Should().Be(short5.Id);

        var all = await accountant.ReportAsync(day);
        Ids(all).Should().Equal(over2.Id, exact.Id, short5.Id);
        all["totals"].Numbers("expectedCash", "countedCash", "variance", "shortages", "overages").Should().Equal(1780, 1777, -3, -5, 2);
        Ids(await accountant.ReportAsync($"{day}&cashierUserId={cashiers[1].Id}")).Should().Equal(over2.Id);
        Ids(await accountant.ReportAsync("cash-reconciliation?from=2026-11-10&to=2026-11-10")).Should().Equal(night.Id);

        var csv = await accountant.CsvAsync(day + "&format=csv");
        csv[0].Should().NotContain("");
        csv[^1].Should().Equal("Total", "", "", "", "", "", "1780.00", "1777.00", "-3.00", "-5.00", "2.00", "", "");

        static Guid[] Ids(ApiResponse report) => [.. report.Items().Select(r => r.GetProperty("session").GetProperty("id").GetGuid())];
    }
}
