using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.IntegrationTests;

/// <summary>Base of every test that touches stock: after each test the ledger and the balances of all batches must agree (INV-01 … INV-03).</summary>
public abstract class InventoryTest(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    protected TestPharmacy Pharmacy { get; } = pharmacy;

    protected string Url { get; } = $"/api/v1/branches/{pharmacy.BranchId}/inventory";

    protected Db Db => Pharmacy.Factory.Services.GetRequiredService<Db>();

    public virtual Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => Pharmacy.AssertLedgerAsync();
}

internal static class StockData
{
    public static Task<StockContext> StockContextAsync(this TestPharmacy pharmacy)
        => pharmacy.Factory.Services.GetRequiredService<StockContexts>().CreateAsync(pharmacy.OrganizationId, pharmacy.BranchId, pharmacy.OwnerId, "test", CancellationToken.None);

    /// <summary>Stock that was already there, written directly with its movement. Expires in a year unless <paramref name="expiry"/> is given.</summary>
    public static async Task<Guid> BatchAsync(this TestPharmacy pharmacy, Guid medicineId, int onHand, DateOnly? expiry = null, decimal cost = 12.5m, string? number = null,
        int reserved = 0, bool quarantined = false, Guid? branch = null, DateTimeOffset? createdAt = null, decimal? price = null)
    {
        var (id, today) = (Guid.CreateVersion7(), (await pharmacy.StockContextAsync()).BusinessDate);
        var expires = expiry ?? today.AddDays(365);
        var status = quarantined ? "Quarantined" : expires <= today ? "Expired" : onHand == 0 ? "Depleted" : "Active";
        await pharmacy.ExecuteAsync("""
            INSERT INTO inventory.batches (id, organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, quarantined_at, quarantine_reason, status, created_at, created_by, selling_price_override)
            VALUES (@id, @o, @b, @m, @number, @expiry, @cost, CASE WHEN @quarantined THEN now() END, CASE WHEN @quarantined THEN 'Recall' END, @status, @created, @u, @price);
            INSERT INTO inventory.batch_balances (batch_id, organization_id, branch_id, medicine_id, on_hand, reserved, last_movement_sequence, updated_at)
            VALUES (@id, @o, @b, @m, @onHand, @reserved, CASE WHEN @onHand > 0 THEN 1 ELSE 2 END, now());
            INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost, source_document_type, source_document_id, occurred_at, business_date, user_id, correlation_id)
            SELECT gen_random_uuid(), @o, @b, @m, @id, v.n, v.type, v.delta, v.balance, @cost, v.document, gen_random_uuid(), now(), @today, @u, 'test'
            FROM (VALUES (1, 'OpeningBalance', greatest(@onHand, 1), greatest(@onHand, 1), 'OpeningBalance'), (2, 'AdjustmentDecrease', -1, 0, 'StockAdjustment')) AS v (n, type, delta, balance, document)
            WHERE v.n = 1 OR @onHand = 0
            """,
            ("id", id), ("o", pharmacy.OrganizationId), ("b", branch ?? pharmacy.BranchId), ("m", medicineId), ("number", number ?? $"T{id:N}"[..20].ToUpperInvariant() + Random.Shared.Next(1000, 9999)), ("expiry", expires), ("cost", cost),
            ("quarantined", quarantined), ("status", status), ("created", createdAt ?? DateTimeOffset.UtcNow), ("u", pharmacy.OwnerId), ("price", (object?)price ?? DBNull.Value), ("onHand", onHand), ("reserved", reserved), ("today", today));
        return id;
    }

    public static async Task<(int OnHand, int Reserved, long Sequence, string Status)> BalanceAsync(this TestPharmacy pharmacy, Guid batchId)
    {
        await using var s = await new Db(pharmacy.ConnectionString).OpenAsync();
        return (await s.QueryAsync("SELECT l.on_hand, l.reserved, l.last_movement_sequence, b.status FROM inventory.batch_balances l JOIN inventory.batches b ON b.id = l.batch_id WHERE l.batch_id = @id",
            r => (r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), r.GetString(3)), ("id", batchId))).Single();
    }

    public static Task<long> MovementCountAsync(this TestPharmacy pharmacy, Guid documentId)
        => pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_movements WHERE source_document_id = @d", ("d", documentId));

    /// <summary>
    /// For every batch: the balance is the sum of its movements (INV-01) and within its limits (INV-02), each movement continues
    /// the balance and the sequence of the one before it without a gap (INV-03), and the last one is what the balance row says.
    /// </summary>
    public static async Task AssertLedgerAsync(this TestPharmacy pharmacy)
    {
        await using var s = await new Db(pharmacy.ConnectionString).OpenAsync();
        var wrong = await s.QueryAsync("""
            WITH chain AS (
                SELECT batch_id, batch_sequence, quantity_delta, balance_after,
                    row_number() OVER w AS position, COALESCE(lag(balance_after) OVER w, 0) AS before
                FROM inventory.stock_movements WINDOW w AS (PARTITION BY batch_id ORDER BY batch_sequence)),
            ledger AS (
                SELECT batch_id, sum(quantity_delta) AS total, max(batch_sequence) AS last,
                    bool_and(position = batch_sequence AND balance_after = before + quantity_delta) AS chained
                FROM chain GROUP BY batch_id)
            SELECT b.id, l.on_hand, g.total, l.last_movement_sequence, g.last, g.chained
            FROM inventory.batches b
            LEFT JOIN inventory.batch_balances l ON l.batch_id = b.id
            LEFT JOIN ledger g ON g.batch_id = b.id
            WHERE l.batch_id IS NULL OR l.on_hand <> COALESCE(g.total, 0) OR l.last_movement_sequence <> COALESCE(g.last, 0)
               OR g.chained IS NOT TRUE OR l.on_hand < 0 OR l.reserved < 0 OR l.reserved > l.on_hand
            """, r => $"batch {r.GetGuid(0)}: on hand {r.GetValue(1)}, ledger {r.GetValue(2)}, sequence {r.GetValue(3)}/{r.GetValue(4)}, chained {r.GetValue(5)}");
        wrong.Should().BeEmpty("the ledger and the balances must agree for every batch");
    }
}
