using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Reconciling;
using Pharmacy.Modules.Organization.Contracts;
using static Pharmacy.IntegrationTests.StockData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-18. The tests damage balances on purpose, so they repair them before the ledger check of the base class.</summary>
public sealed class InventoryReconciliationTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private const string Runs = "/api/v1/inventory/reconciliation-runs";

    private async Task<ApiResponse> RunAsync()
    {
        var run = await Pharmacy.Owner.PostAsync(Runs);
        run.Status.Should().Be(201, run.Text);
        return run;
    }

    private async Task<List<(Guid Batch, string Check, string Expected, string Actual)>> FindingsAsync(ApiResponse run)
        => [.. (await Pharmacy.Owner.GetAsync($"{Runs}/{run.Id}/findings"))["items"].EnumerateArray().Select(f =>
            (f.GetProperty("batchId").GetGuid(), f.GetProperty("checkCode").GetString()!, f.GetProperty("expectedValue").GetString()!, f.GetProperty("actualValue").GetString()!)).Order()];

    private Task ExecuteAsync(string sql, Guid batch) => Pharmacy.ExecuteAsync(sql, ("b", batch));

    [Fact] // US-04-18-AC1, AC2, AC3, AC4, AC5, AC6, TS-04-124, TS-04-125, TS-04-126, TS-04-127, TS-04-128, TS-04-129; transfers of AC5 are deferred (D-17)
    public async Task Injected_differences_are_found_reported_once_and_never_corrected()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var clean = await Pharmacy.BatchAsync(medicine, 100);
        await Pharmacy.SellAsync(await Pharmacy.StockContextAsync(), Line(medicine, 7));
        var drift = await Pharmacy.BatchAsync(medicine, 50);
        var gap = await Pharmacy.BatchAsync(medicine, 0);
        var hole = await Pharmacy.BatchAsync(medicine, 0);
        var stale = await Pharmacy.BatchAsync(medicine, 5, today.AddDays(-1));
        await Pharmacy.BatchAsync(medicine, 5, today);
        var first = await RunAsync();
        first["batchesChecked"].GetInt32().Should().BeGreaterThanOrEqualTo(5);
        (first["openFindings"].GetInt32(), first["newFindings"].GetInt32()).Should().Be((0, 0), "everything was posted through the ledger");

        await ExecuteAsync("UPDATE inventory.batch_balances SET on_hand = 51, reserved = 10 WHERE batch_id = @b", drift);
        await ExecuteAsync("UPDATE inventory.batch_balances SET last_movement_sequence = 3 WHERE batch_id = @b", gap);
        await ExecuteAsync("""
            INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost, source_document_type, source_document_id, occurred_at, business_date, user_id, correlation_id)
            SELECT gen_random_uuid(), organization_id, branch_id, medicine_id, batch_id, 4, 'SaleVoid', 1, 1, unit_cost, 'Sale', gen_random_uuid(), now(), business_date, user_id, 'test' FROM inventory.stock_movements WHERE batch_id = @b AND batch_sequence = 2;
            UPDATE inventory.batch_balances SET on_hand = 1, last_movement_sequence = 4 WHERE batch_id = @b;
            UPDATE inventory.batches SET status = 'Active' WHERE id = @b
            """, hole); // 1, 2, 4
        await ExecuteAsync("UPDATE inventory.batches SET status = 'Active' WHERE id = @b", stale);
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET status = 'Active' WHERE expiry_date = @d", ("d", today)); // the expiry job has not run yet

        var second = await RunAsync();
        (await FindingsAsync(second)).Should().BeEquivalentTo(new[]
        {
            (drift, "ON_HAND_SUM", "50", "51"), (drift, "BALANCE_AFTER", "51", "50"), (drift, "RESERVED_SUM", "0", "10"), (gap, "SEQUENCE_GAP", "2", "3"), (hole, "SEQUENCE_GAP", "3", "4"), (stale, "STATUS_DERIVATION", "Expired", "Active"),
        });
        (await Pharmacy.BalanceAsync(drift)).Should().Be((51, 10, 1L, "Active"), "it reports and does not correct");
        foreach (var (branch, seen) in new[] { (Pharmacy.BranchId, 6), (Pharmacy.OtherBranchId, 0) })
        {
            var manager = await Pharmacy.UserAsync("MANAGER", false, branch);
            (await manager.GetAsync($"{Runs}/{second.Id}/findings"))["items"].GetArrayLength().Should().Be(seen, "a manager sees the findings of the own branches");
            var latest = (await manager.GetAsync(Runs))["items"][0];
            (latest.GetProperty("id").GetGuid(), latest.GetProperty("openFindings").GetInt32(), latest.GetProperty("newFindings").GetInt32()).Should().Be((second.Id, seen, seen));
        }

        (await Pharmacy.ScalarAsync<string>("SELECT parameters ->> 'batchCount' FROM platform.notifications WHERE type = 'RECONCILIATION_DRIFT_DETECTED'")).Should().Be("4");
        (await Pharmacy.AuditCountAsync("INVENTORY.RECONCILIATION_DRIFT_DETECTED", second.Id)).Should().Be(1);

        await ExecuteAsync("UPDATE inventory.batch_balances SET last_movement_sequence = 2 WHERE batch_id = @b", gap);
        await ExecuteAsync("""
            SET LOCAL session_replication_role = replica;
            DELETE FROM inventory.stock_movements WHERE batch_id = @b AND batch_sequence = 4;
            UPDATE inventory.batch_balances SET on_hand = 0, last_movement_sequence = 2 WHERE batch_id = @b;
            UPDATE inventory.batches SET status = 'Depleted' WHERE id = @b
            """, hole);
        var third = await RunAsync();
        (third["openFindings"].GetInt32(), third["newFindings"].GetInt32()).Should().Be((4, 0));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE type = 'RECONCILIATION_DRIFT_DETECTED'")).Should().Be(1, "nothing new was found");
        (await Pharmacy.ScalarAsync<Guid>("SELECT first_run_id FROM inventory.reconciliation_findings WHERE batch_id = @b AND check_code = 'ON_HAND_SUM'", ("b", drift))).Should().Be(second.Id);
        (await Pharmacy.ScalarAsync<bool>("SELECT resolved_at IS NOT NULL FROM inventory.reconciliation_findings WHERE batch_id = @b", ("b", gap))).Should().BeTrue();
        (await FindingsAsync(second)).Should().HaveCount(6, "the history stays");

        await ExecuteAsync("UPDATE inventory.batch_balances SET on_hand = 50, reserved = 0 WHERE batch_id = @b", drift);

        await ExecuteAsync("CREATE TABLE inventory.saved AS SELECT * FROM inventory.batch_balances WHERE batch_id = '" + clean + "'; DELETE FROM inventory.batch_balances WHERE batch_id = @b", clean);
        (await FindingsAsync(await RunAsync())).Where(f => f.Batch == clean).Select(f => (f.Check, f.Expected, f.Actual)).Should().BeEquivalentTo(
            new[] { ("ON_HAND_SUM", "93", "0"), ("BALANCE_AFTER", "0", "93"), ("SEQUENCE_GAP", "2", "0"), ("STATUS_DERIVATION", "Depleted", "Active") }, "a lost balance row is a difference too");
        await Pharmacy.ExecuteAsync("INSERT INTO inventory.batch_balances SELECT * FROM inventory.saved; DROP TABLE inventory.saved");
        (await Pharmacy.BalanceAsync(clean)).OnHand.Should().Be(93);
    }

    [Fact] // SPEC-04 §17: a run that somebody asked for is audited, also when it finds nothing
    public async Task A_run_on_demand_is_audited()
    {
        await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 1);
        var run = await RunAsync();
        (await Pharmacy.AuditCountAsync("INVENTORY.RECONCILIATION_REQUESTED", run.Id)).Should().Be(1);
    }

    [Fact] // US-04-18-AC6, AC7, TS-04-129, TS-04-130
    public async Task Only_one_run_at_a_time_and_only_for_the_whole_organization()
    {
        await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 1);
        await Db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('inventory.reconciliation' || @o, 0))", ("o", Pharmacy.OrganizationId.ToString()));
            var refused = await Pharmacy.Owner.PostAsync(Runs);
            (refused.Status, refused.Code).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
            return Result.Success();
        });
        (await (await Pharmacy.UserAsync("MANAGER")).PostAsync(Runs)).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "a run covers every branch");
        var keeper = await Pharmacy.UserAsync("INVENTORY", allBranches: true);
        foreach (var denied in new[] { await keeper.GetAsync(Runs), await keeper.PostAsync(Runs), await keeper.GetAsync($"{Runs}/{Guid.NewGuid()}/findings") })
        {
            denied.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        }

        (await Pharmacy.Owner.GetAsync($"{Runs}/{Guid.NewGuid()}/findings")).Code.Should().Be("COMMON.NOT_FOUND");
        await RunAsync();
        (await Pharmacy.Owner.GetAsync(Runs + "?pageSize=1"))["items"].GetArrayLength().Should().Be(1);
    }
}

/// <summary>US-04-26: the nightly job and the value of the stock at any time. The days are simulated with a clock.</summary>
public sealed class InventoryValuationTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task RunJobAsync(DateOnly day, int utcHour)
    {
        var services = Pharmacy.Factory.Services;
        var (branches, settings) = (services.GetRequiredService<IBranchDirectory>(), services.GetRequiredService<ISettingsReader>());
        var stockBranches = new StockBranches(Db, branches, new StockContexts(branches, settings, new FixedClock(new DateTimeOffset(day.ToDateTime(new TimeOnly(utcHour, 0)), TimeSpan.Zero))));
        await new NightlyStockJob(stockBranches, new Reconciliation(Db, stockBranches, services.GetRequiredService<IDomainEventPublisher>()), new Valuation(Db, settings)).RunAsync(CancellationToken.None);
    }

    [Fact] // US-04-26-AC1, AC4, TS-04-181, TS-04-184
    public async Task Each_night_values_the_day_that_ended_and_makes_up_for_missed_days()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        await Pharmacy.BatchAsync(medicine, 40, today.AddDays(200), 12.5m);
        await Pharmacy.BatchAsync(medicine, 10, today.AddDays(90), 13);
        await Pharmacy.BatchAsync(medicine, 3, today, 11);
        await Pharmacy.BatchAsync(medicine, 7, today.AddDays(200), 12, quarantined: true);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunJobAsync(today.AddDays(1), 4))); // also when several run at once
        await RunJobAsync(today.AddDays(1), 5);
        await RunJobAsync(today.AddDays(3), 4);

        var valuation = Pharmacy.Factory.Services.GetRequiredService<IInventoryValuation>();
        var snapshots = await valuation.GetSnapshotsAsync(Pharmacy.OrganizationId, Pharmacy.BranchId, today, today.AddDays(9), CancellationToken.None);
        snapshots.Should().Equal(Enumerable.Range(0, 3).Select(i => new ValuationSnapshot(today.AddDays(i), medicine, 40, 500, 10, 130, 3, 33, 7, 84)));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.reconciliation_runs")).Should().Be(2, "one for each night, however often the job runs");
        await RunJobAsync(today.AddDays(4), 12);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.reconciliation_runs")).Should().Be(3);
    }

    [Fact] // US-04-26-AC3, AC5, TS-04-183, TS-04-185
    public async Task The_value_at_a_moment_comes_from_the_ledger()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        await Pharmacy.BatchAsync(medicine, 10, cost: 0.335m, branch: Pharmacy.OtherBranchId);
        await Pharmacy.BatchAsync(medicine, 3, cost: 0.335m, branch: Pharmacy.OtherBranchId);
        var before = DateTimeOffset.UtcNow;
        await Pharmacy.BatchAsync(medicine, 100, cost: 2, branch: Pharmacy.OtherBranchId);
        var url = $"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/valuation";

        var then = await Pharmacy.Owner.GetAsync($"{url}?asOf={Uri.EscapeDataString(before.ToString("O", CultureInfo.InvariantCulture))}");
        (then["total"].GetDecimal(), then["items"][0].GetProperty("onHand").GetInt32()).Should().Be((4.36m, 13), "3.35 and 1.005, each rounded");
        (await Pharmacy.Owner.GetAsync(url))["total"].GetDecimal().Should().Be(204.36m);
        (await Pharmacy.Owner.GetAsync($"{url}?asOf=2100-01-01T00:00:00Z")).Status.Should().Be(400);
    }
}
