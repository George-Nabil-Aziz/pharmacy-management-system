using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;
using static Pharmacy.IntegrationTests.StockData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-04, US-04-05: which batches a sale takes. The rules themselves are tested in FefoTests.</summary>
public sealed class InventoryAllocationTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<StockContext> ContextAsync(int doNotSellDays = 0)
    {
        var context = await Pharmacy.StockContextAsync();
        return context with { DoNotSellThrough = context.BusinessDate.AddDays(doNotSellDays) };
    }

    private async Task<Guid> MedicineAsync() => (await Pharmacy.MedicineAsync()).Id;

    [Fact] // US-04-04-AC2, AC11, TS-04-022
    public async Task A_line_is_split_over_batches_with_their_costs_and_prices()
    {
        var context = await ContextAsync();
        var medicine = await MedicineAsync();
        var y = await Pharmacy.BatchAsync(medicine, 20, context.BusinessDate.AddDays(90), 13.1m, "Y1", price: 95);
        var z = await Pharmacy.BatchAsync(medicine, 5, context.BusinessDate.AddDays(60), 12.5m, "Z1");

        var sold = await Pharmacy.SellAsync(context, Line(medicine, 12));

        sold.Failure.Should().BeNull();
        sold.Lines.Single().Batches.Should().Equal(
            new BatchAllocation(z, "Z1", context.BusinessDate.AddDays(60), 5, 12.5m, null, false), new BatchAllocation(y, "Y1", context.BusinessDate.AddDays(90), 7, 13.1m, 95, false));
        (await Pharmacy.BalanceAsync(z)).Should().Be((0, 0, 2L, "Depleted"));
        (await Pharmacy.BalanceAsync(y)).OnHand.Should().Be(13);
    }

    [Fact] // US-04-04-AC3, TS-04-023, US-04-15-AC6, TS-04-109 (CS-02)
    public async Task Expired_window_quarantined_and_reserved_stock_is_never_sold()
    {
        var context = await ContextAsync(doNotSellDays: 30);
        var (medicine, today) = (await MedicineAsync(), context.BusinessDate);
        var expired = await Pharmacy.BatchAsync(medicine, 9, today);
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET status = 'Active' WHERE id = @id", ("id", expired)); // the nightly job has not run
        await Pharmacy.BatchAsync(medicine, 9, today.AddDays(30));
        await Pharmacy.BatchAsync(medicine, 9, quarantined: true);
        await Pharmacy.BatchAsync(medicine, 4, reserved: 4);
        var good = await Pharmacy.BatchAsync(medicine, 3, today.AddDays(31));

        var refused = await Pharmacy.SellAsync(context, Line(medicine, 4));
        refused.Failure!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
        refused.Shortages.Should().Equal(new StockShortage("L1", medicine, 4, 3));
        (await Pharmacy.SellAsync(context, Line(medicine, 3))).Lines.Single().Batches.Select(b => b.BatchId).Should().Equal(good);

        var allocation = Pharmacy.Factory.Services.GetRequiredService<IInventoryAllocation>();
        (await allocation.GetSellableAsync(context, [medicine], CancellationToken.None)).Should().BeEmpty();
        await Pharmacy.BatchAsync(medicine, 6, today.AddDays(40));
        (await allocation.GetSellableAsync(context, [medicine, Guid.NewGuid()], CancellationToken.None)).Should().Equal(new Dictionary<Guid, SellableStock> { [medicine] = new(6, today.AddDays(40)) });
    }

    [Theory] // US-04-04-AC4, TS-04-024, E-02 (CS-02)
    [InlineData("2026-11-08T21:30:00Z", "2026-11-08", true)]
    [InlineData("2026-11-08T22:30:00Z", "2026-11-09", false)]
    [InlineData("2027-04-29T21:59:59Z", "2027-04-29", true)] // summer time starts at the following midnight
    [InlineData("2027-04-29T22:00:00Z", "2027-04-30", false)]
    public async Task A_batch_expires_at_midnight_in_the_time_zone_of_the_branch(string now, string businessDate, bool sellable)
    {
        var services = Pharmacy.Factory.Services;
        var contexts = new StockContexts(services.GetRequiredService<IBranchDirectory>(), services.GetRequiredService<ISettingsReader>(), new FixedClock(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
        var context = await contexts.CreateAsync(Pharmacy.OrganizationId, Pharmacy.BranchId, Pharmacy.OwnerId, "test", CancellationToken.None);
        context.BusinessDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).Should().Be(businessDate);
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 1, sellable ? context.BusinessDate.AddDays(1) : context.BusinessDate);

        (await services.GetRequiredService<IInventoryAllocation>().PreviewAsync(context, [Line(medicine, 1)], false, CancellationToken.None)).Failure.Should().Match<StockFailure?>(f => f == null == sellable);
    }

    [Fact] // US-04-04-AC5, AC8, TS-04-025
    public async Task A_short_line_refuses_the_whole_sale()
    {
        var context = await ContextAsync();
        var (enough, scarce) = (await MedicineAsync(), await MedicineAsync());
        var batch = await Pharmacy.BatchAsync(enough, 10);
        await Pharmacy.BatchAsync(scarce, 5);

        var refused = await Pharmacy.SellAsync(context, Line(enough, 10), Line(scarce, 3, key: "L2"), Line(scarce, 3, key: "L3"));

        refused.Shortages.Should().Equal(new StockShortage("L3", scarce, 3, 2));
        refused.Failure!.Kind.Should().Be(StockFailureKind.Conflict);
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(10);
    }

    [Fact] // US-04-05-AC1, TS-04-033
    public async Task Choosing_another_batch_is_audited_with_the_sale()
    {
        var context = await ContextAsync();
        var medicine = await MedicineAsync();
        var z = await Pharmacy.BatchAsync(medicine, 5, context.BusinessDate.AddDays(60));
        var y = await Pharmacy.BatchAsync(medicine, 10, context.BusinessDate.AddDays(90));

        (await Pharmacy.SellAsync(context, Line(medicine, 11, y))).Failure!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
        (await Pharmacy.AuditCountAsync("INVENTORY.FEFO_OVERRIDDEN", y)).Should().Be(0);
        var sold = await Pharmacy.SellAsync(context, Line(medicine, 4, y) with { OverrideReason = "Damaged box" });

        sold.Lines.Single().Batches.Select(b => (b.BatchId, b.Quantity, b.IsFefoOverride)).Should().Equal((y, 4, true));
        (await Pharmacy.ScalarAsync<string>("SELECT concat(before_json ->> 'batchId', ' ', after_json ->> 'quantity', ' ', after_json ->> 'reason', ' ', actor_user_id) FROM platform.audit_logs WHERE action = 'INVENTORY.FEFO_OVERRIDDEN' AND entity_id = @y", ("y", y)))
            .Should().Be($"{z} 4 Damaged box {Pharmacy.OwnerId}");
        (await Pharmacy.SellAsync(context, Line(medicine, 1, z))).Lines.Single().Batches[0].IsFefoOverride.Should().BeFalse();
        (await Pharmacy.AuditCountAsync("INVENTORY.FEFO_OVERRIDDEN", z)).Should().Be(0);
    }

    [Fact] // US-04-05-AC4, AC6, TS-04-036, TS-04-038
    public async Task A_chosen_batch_must_be_sellable_and_of_this_branch()
    {
        var context = await ContextAsync();
        var medicine = await MedicineAsync();
        var expired = await Pharmacy.BatchAsync(medicine, 5, context.BusinessDate);
        var elsewhere = await Pharmacy.BatchAsync(medicine, 5, branch: Pharmacy.OtherBranchId);

        foreach (var (batch, reason) in new[] { (expired, "Expired"), (elsewhere, "WrongBranch") })
        {
            var failure = (await Pharmacy.SellAsync(context, Line(medicine, 1, batch))).Failure!;
            (failure.Code, failure.Kind, failure.Extensions!["reason"]).Should().Be(("INVENTORY.BATCH_NOT_SELLABLE", StockFailureKind.Unprocessable, reason));
        }

        (await Pharmacy.SellAsync(context, Line(medicine, 1, Guid.NewGuid()))).Failure!.Kind.Should().Be(StockFailureKind.NotFound);
    }

    [Fact] // US-04-04 validation rules
    public async Task Requests_without_lines_or_with_impossible_quantities_are_refused()
    {
        var context = await ContextAsync();
        (await Pharmacy.SellAsync(context)).Failure!.FieldErrors.Should().ContainKey("lines");
        (await Pharmacy.SellAsync(context, [.. Enumerable.Repeat(Line(Guid.NewGuid(), 1), 201)])).Failure!.FieldErrors.Should().ContainKey("lines");
        (await Pharmacy.SellAsync(context, Line(Guid.NewGuid(), 0), Line(Guid.NewGuid(), 1_000_001))).Failure!.FieldErrors.Should().ContainKeys("lines[0].quantity", "lines[1].quantity");
    }

    [Fact] // US-04-04-AC10, TS-04-030
    public async Task The_preview_shows_batches_and_shortages_without_waiting_for_a_lock()
    {
        var context = await ContextAsync();
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 5);

        await Db.TransactAsync(async s =>
        {
            await StockLedger.LockAsync(s, context, [batch]);
            var watch = Stopwatch.StartNew();
            var preview = await Pharmacy.Owner.PostAsync($"{Url}/fefo-preview", new { lines = new[] { new { lineKey = "A", medicineId = medicine, quantity = 4 }, new { lineKey = "B", medicineId = medicine, quantity = 2 } } });

            preview.Status.Should().Be(200, preview.Text);
            watch.ElapsedMilliseconds.Should().BeLessThan(2500, "it would wait 3 seconds for the lock");
            preview["lines"][0].GetProperty("batches")[0].GetProperty("batchId").GetGuid().Should().Be(batch);
            preview["shortages"][0].GetProperty("sellable").GetInt32().Should().Be(1);
            preview.Text.Should().NotContain("unitCost");
            return Result.Success();
        });

        (await Pharmacy.BalanceAsync(batch)).Should().Be((5, 0, 1L, "Active"));
    }

    [Fact] // US-04-04 error scenarios, US-04-05-AC2, TS-04-031, TS-04-034
    public async Task The_preview_applies_the_rules_of_the_user()
    {
        var context = await ContextAsync();
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 5, context.BusinessDate.AddDays(60));
        var second = await Pharmacy.BatchAsync(medicine, 5, context.BusinessDate.AddDays(90));
        var cashier = await Pharmacy.UserAsync("CASHIER");

        Task<ApiResponse> Preview(TestUser user, Guid of, Guid? batch = null) => user.PostAsync($"{Url}/fefo-preview", new { lines = new[] { new { lineKey = "A", medicineId = of, quantity = 1, explicitBatchId = batch } } });
        var denied = await Preview(cashier, medicine, second);
        (denied.Status, denied.Code).Should().Be((403, "INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED"));
        (await Preview(Pharmacy.Owner, medicine, second)).Status.Should().Be(200);
        (await Preview(cashier, Guid.NewGuid())).Code.Should().Be("COMMON.NOT_FOUND");
        (await cashier.PostAsync($"{Url}/fefo-preview", new { })).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }
}
