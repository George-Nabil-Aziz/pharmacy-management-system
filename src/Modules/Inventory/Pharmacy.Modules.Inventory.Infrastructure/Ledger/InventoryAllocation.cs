using System.Data.Common;
using System.Text.Json;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Ledger;

/// <summary>FEFO allocation for sales (US-04-04, US-04-05).</summary>
public sealed class InventoryAllocation(Db db) : IInventoryAllocation
{
    private const int MaxLines = 200;

    /// <summary>What makes a batch of the branch @b sellable; @through is <see cref="StockContext.DoNotSellThrough"/>. The same rule as <c>BatchFacts.IneligibleReason</c>.</summary>
    internal const string IsSellable = "b.quarantined_at IS NULL AND b.expiry_date > @through AND l.on_hand > l.reserved";

    public async Task<AllocationResult> AllocateAsync(DbTransaction transaction, StockContext context, IReadOnlyList<AllocationLine> lines, bool mayOverrideFefo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        var s = DbSession.Join(transaction, cancellationToken);
        var candidates = await FindCandidatesAsync(s, context, lines);
        if (!candidates.IsSuccess)
        {
            return Refused(candidates.Error!);
        }

        // All sellable batches of the medicines are locked, not only the first ones: when others sell at the same moment the
        // first ones may be empty after the wait, and a second lock step could deadlock.
        var stock = await StockLedger.LockAsync(s, context, candidates.Value!);
        var result = Choose(context, lines, stock.Batches, mayOverrideFefo);
        foreach (var line in result.Error is null ? result.Lines.Where(l => l.OverriddenBatchId is not null) : [])
        {
            var chosen = line.Picks[0].Batch.Facts;
            await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(context.OrganizationId, context.BranchId, context.UserId, "INVENTORY.FEFO_OVERRIDDEN", "Batch", chosen.Id,
                JsonSerializer.Serialize(new { batchId = line.OverriddenBatchId }),
                JsonSerializer.Serialize(new { batchId = chosen.Id, medicineId = chosen.MedicineId, quantity = line.Line.Quantity, reason = lines.First(l => l.LineKey == line.Line.Key).OverrideReason }),
                context.CorrelationId), s.Ct);
        }

        return Map(result);
    }

    public async Task<AllocationResult> PreviewAsync(StockContext context, IReadOnlyList<AllocationLine> lines, bool mayOverrideFefo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);
        await using var s = await db.OpenAsync(cancellationToken);
        var candidates = await FindCandidatesAsync(s, context, lines);
        return candidates.IsSuccess
            ? Map(Choose(context, lines, await s.QueryAsync(StockLedger.SelectStock + " AND b.id = ANY(@ids)", StockLedger.MapStock,
                ("o", context.OrganizationId), ("b", context.BranchId), ("ids", candidates.Value!)), mayOverrideFefo))
            : Refused(candidates.Error!);
    }

    public async Task<IReadOnlyDictionary<Guid, SellableStock>> GetSellableAsync(StockContext context, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync($"""
            SELECT b.medicine_id, sum(l.on_hand - l.reserved)::integer, min(b.expiry_date)
            FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            WHERE b.organization_id = @o AND b.branch_id = @b AND b.medicine_id = ANY(@medicines) AND {IsSellable} GROUP BY b.medicine_id
            """, r => (Id: r.GetGuid(0), Stock: new SellableStock(r.GetInt32(1), r.GetFieldValue<DateOnly>(2))),
            ("o", context.OrganizationId), ("b", context.BranchId), ("medicines", medicineIds.ToArray()), ("through", context.DoNotSellThrough))).ToDictionary(m => m.Id, m => m.Stock);
    }

    /// <summary>The batches to look at: every sellable batch of the medicines and the ones the user picked, whatever their state.</summary>
    private static async Task<Result<Guid[]>> FindCandidatesAsync(DbSession s, StockContext context, IReadOnlyList<AllocationLine> lines)
    {
        var errors = new FieldErrors();
        errors.AddIf(lines.Count is < 1 or > MaxLines, "lines", "INVENTORY.DOCUMENT_LINES_INVALID");
        for (var i = 0; i < lines.Count; i++)
        {
            errors.Quantity($"lines[{i}].quantity", lines[i].Quantity);
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<Guid[]>.Failure(invalid);
        }

        var picked = lines.Where(l => l.ExplicitBatchId is not null).Select(l => l.ExplicitBatchId!.Value).Distinct().ToArray();
        if (picked.Length > 0)
        {
            var known = (await s.QueryAsync("SELECT id, branch_id FROM inventory.batches WHERE organization_id = @o AND id = ANY(@ids)", r => (Id: r.GetGuid(0), BranchId: r.GetGuid(1)),
                ("o", context.OrganizationId), ("ids", picked))).ToDictionary(b => b.Id, b => b.BranchId);
            if (known.Count < picked.Length)
            {
                return Result<Guid[]>.Failure(InventoryErrors.NotFound);
            }

            if (known.FirstOrDefault(b => b.Value != context.BranchId) is { Key: var other } && other != Guid.Empty)
            {
                return Result<Guid[]>.Failure(InventoryErrors.BatchNotSellable(other, "WrongBranch"));
            }
        }

        var sellable = await s.QueryAsync($"""
            SELECT b.id FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            WHERE b.organization_id = @o AND b.branch_id = @b AND b.medicine_id = ANY(@medicines) AND {IsSellable}
            """, r => r.GetGuid(0), ("o", context.OrganizationId), ("b", context.BranchId), ("medicines", lines.Select(l => l.MedicineId).Distinct().ToArray()), ("through", context.DoNotSellThrough));
        return Result<Guid[]>.Success([.. sellable.Union(picked)]);
    }

    private static FefoResult Choose(StockContext context, IReadOnlyList<AllocationLine> lines, IReadOnlyCollection<BatchStock> batches, bool mayOverride)
        => Fefo.Allocate([.. lines.Select(l => new FefoLine(l.LineKey, l.MedicineId, l.Quantity, l.ExplicitBatchId))], batches, context.BusinessDate, context.DoNotSellThrough, mayOverride);

    private static AllocationResult Refused(Error error) => new([], [], error.ToFailure());

    private static AllocationResult Map(FefoResult result) => new(
        [.. result.Lines.Select(l => new AllocatedLine(l.Line.Key, l.Line.MedicineId, [.. l.Picks.Select(p => new BatchAllocation(p.Batch.Facts.Id, p.Batch.Facts.BatchNumber, p.Batch.Facts.ExpiryDate,
            p.Quantity, p.Batch.Facts.UnitCost, p.Batch.Facts.SellingPriceOverride, l.OverriddenBatchId is not null))]))],
        [.. result.Shortages.Select(s => new StockShortage(s.LineKey, s.MedicineId, s.Requested, s.Sellable))],
        result.Error?.ToFailure());
}
