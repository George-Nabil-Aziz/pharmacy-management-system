using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <param name="ExplicitBatchId">The batch the user picked, which must cover the whole line; null for the FEFO choice.</param>
public sealed record FefoLine(string Key, Guid MedicineId, int Quantity, Guid? ExplicitBatchId = null);

public sealed record FefoPick(BatchStock Batch, int Quantity);

/// <param name="OverriddenBatchId">The batch FEFO would have taken first, when the user picked another one.</param>
public sealed record FefoAllocation(FefoLine Line, IReadOnlyList<FefoPick> Picks, Guid? OverriddenBatchId);

public sealed record FefoShortage(string LineKey, Guid MedicineId, int Requested, int Sellable);

/// <param name="Lines">The lines that can be served.</param>
/// <param name="Error">Set when a line cannot be served or may not have its batch: then nothing may be sold.</param>
public sealed record FefoResult(IReadOnlyList<FefoAllocation> Lines, IReadOnlyList<FefoShortage> Shortages, Error? Error);

/// <summary>First expired, first out (SPEC-04 §6.2): which batches serve the lines of a sale.</summary>
public static class Fefo
{
    /// <summary>
    /// Serves the lines in their order. Lines of one medicine share its stock. <paramref name="batches"/> may contain batches
    /// that cannot be sold; they are left out here.
    /// </summary>
    public static FefoResult Allocate(IReadOnlyList<FefoLine> lines, IReadOnlyCollection<BatchStock> batches, DateOnly businessDate, DateOnly doNotSellThrough, bool mayOverride)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var all = batches.ToDictionary(b => b.Facts.Id);
        var sellable = batches.Where(b => b.Facts.IneligibleReason(businessDate, doNotSellThrough) is null && b.Available > 0)
            .OrderBy(b => b.Facts.ExpiryDate).ThenBy(b => b.Facts.CreatedAt).ThenBy(b => b.Facts.Id).ToLookup(b => b.Facts.MedicineId);
        var left = batches.ToDictionary(b => b.Facts.Id, b => b.Available);
        var (served, shortages) = (new List<FefoAllocation>(), new List<FefoShortage>());

        foreach (var line in lines)
        {
            var candidates = sellable[line.MedicineId].Where(b => left[b.Facts.Id] > 0).ToList();
            Guid? overridden = null;
            if (line.ExplicitBatchId is { } id)
            {
                var chosen = all[id];
                if (chosen.Facts.MedicineId != line.MedicineId || chosen.Facts.IneligibleReason(businessDate, doNotSellThrough) is not null)
                {
                    return new FefoResult([], [], InventoryErrors.BatchNotSellable(id, chosen.Facts.MedicineId != line.MedicineId ? "WrongMedicine" : chosen.Facts.IneligibleReason(businessDate, doNotSellThrough)!));
                }

                var first = candidates.FirstOrDefault()?.Facts.Id;
                overridden = first == id ? null : first;
                if (overridden is not null && !mayOverride)
                {
                    return new FefoResult([], [], InventoryErrors.FefoOverrideNotPermitted);
                }

                candidates = [.. candidates.Where(b => b.Facts.Id == id)];
            }

            var available = candidates.Sum(b => (long)left[b.Facts.Id]);
            if (available < line.Quantity)
            {
                shortages.Add(new FefoShortage(line.Key, line.MedicineId, line.Quantity, (int)available));
                continue;
            }

            var (picks, needed) = (new List<FefoPick>(), line.Quantity);
            foreach (var batch in candidates.TakeWhile(_ => needed > 0))
            {
                var take = Math.Min(needed, left[batch.Facts.Id]);
                picks.Add(new FefoPick(batch, take));
                left[batch.Facts.Id] -= take;
                needed -= take;
            }

            served.Add(new FefoAllocation(line, picks, overridden));
        }

        return new FefoResult(served, shortages, shortages.Count == 0 ? null
            : InventoryErrors.InsufficientStock([.. shortages.Select(s => new { lineKey = s.LineKey, medicineId = s.MedicineId, requested = s.Requested, sellable = s.Sellable })]));
    }
}
