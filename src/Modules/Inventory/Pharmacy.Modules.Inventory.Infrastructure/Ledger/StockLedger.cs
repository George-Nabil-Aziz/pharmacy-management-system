using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <summary>One movement to write. The quantity is positive; the type gives the sign.</summary>
public sealed record Posting(Guid BatchId, MovementType Type, int Quantity, Guid? LineId);

/// <summary>Batches whose balance rows are locked until the transaction ends.</summary>
public sealed class LockedStock
{
    private readonly Dictionary<Guid, BatchStock> _batches;

    internal LockedStock(IEnumerable<BatchStock> batches) => _batches = batches.ToDictionary(b => b.Facts.Id);

    public IReadOnlyCollection<BatchStock> Batches => _batches.Values;

    public BatchStock? Find(Guid batchId) => _batches.GetValueOrDefault(batchId);

    /// <summary>The batch, or an exception when it was not locked: writing it could lose the change of another transaction.</summary>
    internal BatchStock Get(Guid batchId) => Find(batchId) ?? throw new InvalidOperationException($"Batch {batchId} was not locked.");
}

/// <summary>
/// The only code that writes balances and movements (ADR-003). It works in the caller's transaction and never commits.
/// First <see cref="LockAsync"/> once with every batch of the document, then <see cref="PostAsync"/>.
/// </summary>
public static class StockLedger
{
    /// <summary>
    /// The single lock step of a document (BR-04-007): every transaction locks balances in the order of the batch id, so two
    /// of them never wait for each other. Batches of another branch, and unknown ones, are missing from the result.
    /// </summary>
    public static async Task<LockedStock> LockAsync(DbSession s, StockContext context, IReadOnlyCollection<Guid> batchIds)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(context);
        (string, object?)[] parameters = [("o", context.OrganizationId), ("b", context.BranchId), ("ids", batchIds.Distinct().ToArray())];
        await s.ExecuteAsync("""
            SELECT 1 FROM inventory.batch_balances WHERE organization_id = @o AND branch_id = @b AND batch_id = ANY(@ids) ORDER BY batch_id FOR UPDATE
            """, parameters);

        // A second statement, because after a wait the first one still sees the batch row as it was before it.
        return new LockedStock(await s.QueryAsync(SelectStock + " AND b.id = ANY(@ids)", MapStock, parameters));
    }

    /// <summary>The same lock for batches of every branch, for a recall. The result is not for posting: a document belongs to one branch.</summary>
    internal static async Task<LockedStock> LockEverywhereAsync(DbSession s, Guid organizationId, Guid[] batchIds)
    {
        (string, object?)[] parameters = [("o", organizationId), ("ids", batchIds)];
        await s.ExecuteAsync("SELECT 1 FROM inventory.batch_balances WHERE organization_id = @o AND batch_id = ANY(@ids) ORDER BY batch_id FOR UPDATE", parameters);
        return new LockedStock(await s.QueryAsync(SelectEverywhere + " AND b.id = ANY(@ids)", MapStock, parameters));
    }

    /// <summary>
    /// Writes the movements of one document, the new balances and the derived status of the batches. When one movement is
    /// refused nothing is written, and the caller must return the error so that its transaction rolls back.
    /// </summary>
    public static async Task<Error?> PostAsync(DbSession s, StockContext context, LockedStock stock, Guid documentId, IReadOnlyList<Posting> postings)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(stock);
        ArgumentNullException.ThrowIfNull(postings);
        var movements = new List<(Posting Posting, BatchStock Batch, LedgerEntry Entry)>(postings.Count);
        foreach (var posting in postings)
        {
            var batch = stock.Get(posting.BatchId);
            var applied = batch.Apply(posting.Type, posting.Quantity);
            if (!applied.IsSuccess)
            {
                return applied.Error;
            }

            movements.Add((posting, batch, applied.Value!));
        }

        await s.ExecuteAsync("""
            INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost,
                source_document_type, source_document_id, source_line_id, occurred_at, business_date, user_id, correlation_id)
            SELECT m.id, @o, @b, m.medicine, m.batch, m.sequence, m.type, m.delta, m.balance, m.cost, m.document_type, @document, m.line, @at, @date, @u, @correlation
            FROM unnest(@ids, @medicines, @batches, @sequences, @types, @deltas, @balances, @costs, @documentTypes, @lines) WITH ORDINALITY
                AS m (id, medicine, batch, sequence, type, delta, balance, cost, document_type, line, position) ORDER BY m.position
            """,
            ("o", context.OrganizationId), ("b", context.BranchId), ("document", documentId), ("at", context.At.UtcDateTime), ("date", context.BusinessDate), ("u", context.UserId), ("correlation", context.CorrelationId),
            ("ids", movements.Select(_ => Guid.CreateVersion7()).ToArray()),
            ("medicines", movements.Select(m => m.Batch.Facts.MedicineId).ToArray()),
            ("batches", movements.Select(m => m.Batch.Facts.Id).ToArray()),
            ("sequences", movements.Select(m => m.Entry.BatchSequence).ToArray()),
            ("types", movements.Select(m => m.Posting.Type.Code).ToArray()),
            ("deltas", movements.Select(m => m.Entry.QuantityDelta).ToArray()),
            ("balances", movements.Select(m => m.Entry.BalanceAfter).ToArray()),
            ("costs", movements.Select(m => m.Batch.Facts.UnitCost).ToArray()),
            ("documentTypes", movements.Select(m => m.Posting.Type.SourceDocumentType).ToArray()),
            ("lines", movements.Select(m => m.Posting.LineId).ToArray()));

        var batches = movements.Select(m => m.Batch).Distinct().ToList();
        var ids = batches.Select(b => b.Facts.Id).ToArray();
        var updated = await s.ExecuteAsync("""
            UPDATE inventory.batch_balances b SET on_hand = n.on_hand, reserved = n.reserved, last_movement_sequence = n.sequence, updated_at = @at
            FROM unnest(@ids, @onHand, @reserved, @sequences, @read) AS n (id, on_hand, reserved, sequence, read)
            WHERE b.organization_id = @o AND b.batch_id = n.id AND b.last_movement_sequence = n.read
            """, ("at", context.At.UtcDateTime), ("o", context.OrganizationId), ("ids", ids), ("onHand", batches.Select(b => b.OnHand).ToArray()), ("reserved", batches.Select(b => b.Reserved).ToArray()),
            ("sequences", batches.Select(b => b.LastSequence).ToArray()), ("read", batches.Select(b => b.ReadSequence).ToArray()));
        if (updated != batches.Count)
        {
            throw new InvalidOperationException("A balance changed after it was locked. Post each document with one call.");
        }

        await s.ExecuteAsync("""
            UPDATE inventory.batches b SET status = n.status FROM unnest(@ids, @statuses) AS n (id, status)
            WHERE b.organization_id = @o AND b.id = n.id AND b.status <> n.status
            """, ("o", context.OrganizationId), ("ids", ids),
            ("statuses", batches.Select(b => BatchStatus.Derive(b.Facts.IsQuarantined, b.Facts.ExpiryDate, b.OnHand, context.BusinessDate)).ToArray()));
        return null;
    }

    /// <summary>Writes the changed reservations of locked batches. The rows of <c>stock_reservations</c> say who holds them.</summary>
    internal static async Task SaveReservedAsync(DbSession s, StockContext context, LockedStock stock)
    {
        var changed = stock.Batches.Where(b => b.Reserved != b.ReadReserved).ToList();
        await s.ExecuteAsync("""
            UPDATE inventory.batch_balances b SET reserved = n.reserved, updated_at = @at FROM unnest(@ids, @reserved) AS n (id, reserved) WHERE b.organization_id = @o AND b.batch_id = n.id
            """, ("at", context.At.UtcDateTime), ("o", context.OrganizationId), ("ids", changed.Select(b => b.Facts.Id).ToArray()), ("reserved", changed.Select(b => b.Reserved).ToArray()));
    }

    /// <summary>The empty balances of batches created in this transaction.</summary>
    internal static Task<int> OpenBalancesAsync(DbSession s, StockContext context, Guid[] batchIds)
        => s.ExecuteAsync("""
            INSERT INTO inventory.batch_balances (batch_id, organization_id, branch_id, medicine_id, updated_at)
            SELECT id, organization_id, branch_id, medicine_id, @at FROM inventory.batches WHERE organization_id = @o AND id = ANY(@ids)
            """, ("at", context.At.UtcDateTime), ("o", context.OrganizationId), ("ids", batchIds));

    /// <summary>Batches of the branch @b with their balances.</summary>
    internal const string SelectStock = SelectEverywhere + " AND b.branch_id = @b";

    private const string SelectEverywhere = """
        SELECT b.id, b.medicine_id, b.batch_number, b.expiry_date, b.unit_cost, b.selling_price_override, b.quarantined_at IS NOT NULL AS quarantined, b.created_at,
            l.on_hand, l.reserved, l.last_movement_sequence
        FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
        WHERE b.organization_id = @o
        """;

    internal static BatchStock MapStock(NpgsqlDataReader r) => new(
        new BatchFacts(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.Get<decimal?>("selling_price_override"), r.GetBoolean(6), r.GetFieldValue<DateTimeOffset>(7)),
        r.GetInt32(8), r.GetInt32(9), r.GetInt64(10));
}
