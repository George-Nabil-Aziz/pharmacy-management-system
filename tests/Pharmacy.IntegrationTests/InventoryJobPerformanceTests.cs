using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Reconciling;
using Xunit.Abstractions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-15-AC1, TS-04-107 (NFR-04-007): 100,000 batches expire at once. The reconciliation runs on the same data; its full volume (TS-04-131) belongs to the performance plan.</summary>
[Trait("Category", "Performance")]
[Collection("Performance")]
public sealed class InventoryJobPerformanceTests(TestPharmacy pharmacy, ITestOutputHelper output) : InventoryTest(pharmacy)
{
    private const string Generate = """
        SET LOCAL session_replication_role = replica;
        INSERT INTO inventory.batches (id, organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, status, created_at, created_by)
        SELECT gen_random_uuid(), @o, @b, @m, 'P' || n, @today, 1, 'Active', now(), @u FROM generate_series(1, 100000) AS n;
        INSERT INTO inventory.batch_balances (batch_id, organization_id, branch_id, medicine_id, on_hand, last_movement_sequence, updated_at)
        SELECT id, organization_id, branch_id, medicine_id, 5, 1, now() FROM inventory.batches;
        INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost, source_document_type, source_document_id, occurred_at, business_date, user_id, correlation_id)
        SELECT gen_random_uuid(), organization_id, branch_id, medicine_id, id, 1, 'OpeningBalance', 5, 5, 1, 'OpeningBalance', @m, now(), @today, @u, 'test' FROM inventory.batches;
        """;

    [Fact]
    public async Task A_hundred_thousand_batches_expire_within_five_minutes()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        await Pharmacy.ExecuteAsync(Generate, ("o", Pharmacy.OrganizationId), ("b", Pharmacy.BranchId), ("m", medicine), ("u", Pharmacy.OwnerId), ("today", (await Pharmacy.StockContextAsync()).BusinessDate));
        await Pharmacy.ExecuteAsync("ANALYZE inventory.batches, inventory.batch_balances, inventory.stock_movements");

        var watch = Stopwatch.StartNew();
        await ActivatorUtilities.CreateInstance<ExpiryJob>(Pharmacy.Factory.Services).RunAsync(CancellationToken.None);
        var expiry = watch.Elapsed;
        watch.Restart();
        var run = await Pharmacy.Factory.Services.GetRequiredService<Reconciliation>().RunAsync(Pharmacy.OrganizationId, null, CancellationToken.None);
        output.WriteLine($"expiry {expiry.TotalSeconds:0.0} s, reconciliation {watch.Elapsed.TotalSeconds:0.0} s");

        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE status = 'Expired'")).Should().Be(100_000);
        (run.Value!.BatchesChecked, run.Value.OpenFindings).Should().Be((100_000, 0));
        expiry.Should().BeLessThan(TimeSpan.FromMinutes(5));
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5));
    }
}
