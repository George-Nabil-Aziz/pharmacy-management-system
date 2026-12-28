using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

/// <summary>Writes the movements of an adjustment or write-off (US-04-11, US-04-13).</summary>
public sealed class DocumentPosting(IMedicineLocks medicineLocks)
{
    /// <summary>Lock order: the caller holds the document; then medicines that get stock, new batches, and all balances in one step.</summary>
    internal async Task<Error?> PostAsync(DbSession s, StockContext context, StockDocumentView document, IReadOnlyList<DocumentLine> lines)
    {
        var inbound = lines.Where(l => l.Direction != Direction.Decrease).ToList();
        var medicines = inbound.Count == 0 ? null : await medicineLocks.LockAsync(s.Transaction!, context.OrganizationId, [.. inbound.Select(l => l.MedicineId)], s.Ct);

        // Only stock that was not known before needs an active medicine: a correction is still possible later (E-20).
        var found = lines.Where(l => l.BatchId is null).ToList();
        if (found.Find(l => medicines![l.MedicineId].IsActive == false) is { } inactive)
        {
            return InventoryErrors.MedicineInactive(inactive.MedicineId);
        }

        var targets = await CreateBatchesAsync(s, context, found, lines);
        if (!targets.IsSuccess)
        {
            return targets.Error;
        }

        var stock = await StockLedger.LockAsync(s, context, [.. lines.Where(l => l.BatchId is not null).Select(l => l.BatchId!.Value), .. targets.Value!.Values]);
        return Check(context, document.WriteOffType, stock, lines, targets.Value!)
            ?? await StockLedger.PostAsync(s, context, stock, document.Id, [.. lines.SelectMany(l => Postings(document, l, targets.Value))]);
    }

    /// <summary>The batch that gets the stock, for every line that describes one.</summary>
    private static async Task<Result<Dictionary<Guid, Guid>>> CreateBatchesAsync(DbSession s, StockContext context, List<DocumentLine> found, IReadOnlyList<DocumentLine> lines)
    {
        var targets = new Dictionary<Guid, Guid>();
        if (found.Count > 0)
        {
            if (await OpeningBalanceService.CheckPricesAsync(s, context, lines, "newBatch.sellingPriceOverride") is { } repriced)
            {
                return Result<Dictionary<Guid, Guid>>.Failure(repriced);
            }

            var created = await InboundBatches.FindOrCreateAsync(s, context, [.. found.Select(OpeningBalanceService.KeyOf)], OpeningBalanceService.PricesOf(found));
            if (!created.IsSuccess)
            {
                return Result<Dictionary<Guid, Guid>>.Failure(created.Error!);
            }

            found.ForEach(l => targets.Add(l.Id, created.Value![OpeningBalanceService.KeyOf(l)]));
        }

        var moved = lines.Where(l => l.Direction == Direction.Reclassify).ToList();
        if (moved.Count > 0)
        {
            // The corrected batch keeps the cost, supplier and price of the wrong one: only its label was wrong.
            var sources = (await s.QueryAsync("SELECT id, unit_cost, supplier_id, selling_price_override FROM inventory.batches WHERE organization_id = @o AND branch_id = @b AND id = ANY(@ids)",
                r => (Id: r.GetGuid(0), Cost: r.GetDecimal(1), Supplier: r.Get<Guid?>("supplier_id"), Price: r.Get<decimal?>("selling_price_override")),
                ("o", context.OrganizationId), ("b", context.BranchId), ("ids", moved.Select(l => l.BatchId!.Value).ToArray()))).ToDictionary(b => b.Id);
            BatchKey KeyOf(DocumentLine l) => new(l.MedicineId, l.BatchNumber!, l.ExpiryDate!.Value, sources[l.BatchId!.Value].Cost, sources[l.BatchId!.Value].Supplier);
            var prices = moved.Where(l => sources[l.BatchId!.Value].Price is not null).GroupBy(KeyOf).ToDictionary(g => g.Key, g => sources[g.First().BatchId!.Value].Price!.Value);
            var created = await InboundBatches.FindOrCreateAsync(s, context, [.. moved.Select(KeyOf)], prices, allowOtherExpiry: true);
            if (!created.IsSuccess)
            {
                return Result<Dictionary<Guid, Guid>>.Failure(created.Error!);
            }

            moved.ForEach(l => targets.Add(l.Id, created.Value![KeyOf(l)]));
        }

        return Result<Dictionary<Guid, Guid>>.Success(targets);
    }

    private static IEnumerable<Posting> Postings(StockDocumentView document, DocumentLine line, Dictionary<Guid, Guid> targets)
    {
        if (line.Direction != Direction.Increase)
        {
            var type = document.WriteOffType switch { null => MovementType.AdjustmentDecrease, "Expired" => MovementType.WriteOffExpired, _ => MovementType.WriteOffDamaged };
            yield return new Posting(line.BatchId!.Value, type, line.Quantity, line.Id);
        }

        if (line.Direction != Direction.Decrease)
        {
            yield return new Posting(targets.TryGetValue(line.Id, out var target) ? target : line.BatchId!.Value, MovementType.AdjustmentIncrease, line.Quantity, line.Id);
        }
    }

    /// <summary>What the lines need of the batches now. Reports every line that takes more than there is.</summary>
    private static Error? Check(StockContext context, string? writeOffType, LockedStock stock, IReadOnlyList<DocumentLine> lines, Dictionary<Guid, Guid> targets)
    {
        if (lines.Any(l => l.BatchId is { } id && stock.Find(id) is null))
        {
            return InventoryErrors.NotFound;
        }

        if (lines.Any(l => l.Direction == Direction.Reclassify && targets[l.Id] == l.BatchId))
        {
            return InventoryErrors.ReclassificationInvalid;
        }

        // A new label must not make blocked stock sellable; only the release does (BR-04-027).
        if (lines.FirstOrDefault(l => l.Direction == Direction.Reclassify && stock.Find(l.BatchId!.Value)!.Facts.IsQuarantined && !stock.Find(targets[l.Id])!.Facts.IsQuarantined) is { } escaping)
        {
            var source = stock.Find(escaping.BatchId!.Value)!.Facts;
            return InventoryErrors.BatchQuarantined([new { medicineId = source.MedicineId, batchNumber = source.BatchNumber }]);
        }

        var taken = lines.Where(l => l.Direction != Direction.Increase).Select(l => (Batch: stock.Find(l.BatchId!.Value)!, l.Quantity)).ToList();
        if (writeOffType == "Expired" && taken.Find(t => t.Batch.Facts.ExpiryDate > context.BusinessDate) is { Batch: { } fresh })
        {
            return InventoryErrors.WriteOffNotExpired(fresh.Facts.Id);
        }

        var shortages = taken.Where(t => t.Quantity > t.Batch.Available)
            .Select(t => (object)new { batchId = t.Batch.Facts.Id, medicineId = t.Batch.Facts.MedicineId, requested = t.Quantity, sellable = t.Batch.Available }).ToList();
        return shortages.Count == 0 ? null : InventoryErrors.InsufficientStock(shortages);
    }
}
