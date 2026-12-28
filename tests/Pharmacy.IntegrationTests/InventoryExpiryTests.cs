using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-15 and the expiry part of US-10-09. The days are simulated with a clock; the only test, because the job reads every batch.</summary>
public sealed class InventoryExpiryTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal static DateTimeOffset Noon(StockContext context) => new(context.BusinessDate.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero); // 12:00 or 13:00 in Cairo

    /// <summary>One run of the job for the main branch at a moment.</summary>
    internal static async Task RunJobAsync(TestPharmacy pharmacy, DateTimeOffset now)
    {
        var services = pharmacy.Factory.Services;
        var (branches, settings) = (services.GetRequiredService<IBranchDirectory>(), services.GetRequiredService<ISettingsReader>());
        var db = services.GetRequiredService<Db>();
        await new ExpiryJob(db, new StockBranches(db, branches, new StockContexts(branches, settings, new FixedClock(now))), settings, services.GetRequiredService<IDomainEventPublisher>()).RunAsync(CancellationToken.None);
    }

    private Task RunAsync(DateOnly day, int utcHour) => RunJobAsync(Pharmacy, new DateTimeOffset(day.ToDateTime(new TimeOnly(utcHour, 5)), TimeSpan.Zero));

    private Task<string> NotificationsAsync(DateOnly day)
        => Pharmacy.ScalarAsync<string>("SELECT COALESCE(string_agg(type || ' ' || (parameters ->> 'batchCount') || ' ' || (parameters ->> 'valuation'), ', ' ORDER BY type), '') FROM platform.notifications WHERE parameters ->> 'businessDate' = @d",
            ("d", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

    [Fact] // US-04-15-AC1, AC2, AC3, AC4, AC5, TS-04-102, TS-04-103, TS-04-104, TS-04-105, TS-04-106, FR-10-026
    public async Task Batches_expire_and_are_reported_once_in_the_morning()
    {
        var day = new DateOnly(2030, 1, 10);
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var expired = await Pharmacy.BatchAsync(medicine, 5, day, 2);
        var emptyExpired = await Pharmacy.BatchAsync(medicine, 0, day.AddDays(-1));
        var quarantined = await Pharmacy.BatchAsync(medicine, 1, day.AddDays(-8), 1, quarantined: true);
        var ahead = await Pharmacy.BatchAsync(medicine, 10, day.AddDays(90), 1.5m);
        await Pharmacy.BatchAsync(medicine, 4, day.AddDays(91), 1);
        await Pharmacy.BatchAsync(medicine, 0, day.AddDays(20));
        await Pharmacy.BatchAsync(medicine, 7, day.AddDays(93), 1);

        await RunAsync(day.AddDays(-1), 22); // 00:05 in Cairo
        (await Pharmacy.BalanceAsync(expired)).Status.Should().Be("Expired");
        (await Pharmacy.BalanceAsync(emptyExpired)).Status.Should().Be("Expired");
        (await Pharmacy.BalanceAsync(quarantined)).Status.Should().Be("Quarantined");
        (await NotificationsAsync(day)).Should().BeEmpty("nobody is notified at night");

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync(day, 4))); // 06:05, several at once
        await RunAsync(day, 9);
        (await NotificationsAsync(day)).Should().Be("EXPIRED_DETECTED 2 11.00, NEAR_EXPIRY 1 15.00");
        await Pharmacy.BatchAsync(medicine, 6, day.AddDays(30), 1);
        await RunAsync(day, 15);
        (await NotificationsAsync(day)).Should().Be("EXPIRED_DETECTED 2 11.00, NEAR_EXPIRY 1 15.00", "at most one of each type a day (FR-10-026)");

        await RunAsync(day.AddDays(3), 9); // two days were missed
        (await NotificationsAsync(day.AddDays(3))).Should().Be("NEAR_EXPIRY 3 17.00", "only batches that were not reported before, also the one that came too late three days ago");
        await RunAsync(day.AddDays(4), 9);
        (await NotificationsAsync(day.AddDays(4))).Should().BeEmpty();

        // Reported while the clock of the server was a year ahead
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET near_expiry_reported_on = @d WHERE id = @b", ("d", day.AddDays(365)), ("b", ahead));
        await RunAsync(day.AddDays(5), 9);
        await RunAsync(day.AddDays(6), 9);
        (await NotificationsAsync(day.AddDays(5))).Should().Be("NEAR_EXPIRY 1 15.00");
        (await NotificationsAsync(day.AddDays(6))).Should().BeEmpty("it is reported once");

        // 0.005 each: the report rounds every batch to 0.01, a total that is rounded once would be 0.02 (amended 2026-12-28).
        for (var i = 0; i < 3; i++)
        {
            await Pharmacy.BatchAsync(medicine, 1, day.AddDays(31), 0.005m);
        }

        await RunAsync(day.AddDays(7), 9);
        (await NotificationsAsync(day.AddDays(7))).Should().Be("NEAR_EXPIRY 3 0.03");
    }
}
