using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <param name="BatchId">The batch the user picked; null for the first to expire.</param>
public sealed record SupplierReturnLine(Guid MedicineId, int Quantity, Guid? BatchId);

/// <param name="Requested">The part that the lines asked of this batch by name.</param>
/// <param name="IsManual">The user picked batches of this medicine, and that is not what FEFO takes.</param>
public sealed record SupplierReturnPick(BatchStock Batch, int Quantity, int Requested, bool IsManual);

/// <param name="Shortages">The key is the position of the line, from 0.</param>
public sealed record SupplierReturnPlan(IReadOnlyList<SupplierReturnPick> Picks, IReadOnlyList<FefoShortage> Shortages)
{
    /// <summary>
    /// Which batches serve the lines (BR-05-018). Picked batches come first and the other lines share the rest, first expired,
    /// first out, so the order of the lines does not matter.
    /// </summary>
    /// <param name="batches">The batches of the supplier. Everything available counts, also expired and quarantined stock (BR-04-010).</param>
    public static SupplierReturnPlan Make(IReadOnlyList<SupplierReturnLine> lines, IReadOnlyCollection<BatchStock> batches)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var byMedicine = batches.OrderBy(b => b.Facts.ExpiryDate).ThenBy(b => b.Facts.CreatedAt).ThenBy(b => b.Facts.Id).ToLookup(b => b.Facts.MedicineId);
        var (picks, shortages) = (new List<SupplierReturnPick>(), new List<FefoShortage>());
        foreach (var medicine in lines.Index().GroupBy(l => l.Item.MedicineId))
        {
            var candidates = byMedicine[medicine.Key].ToList();
            var left = candidates.ToDictionary(b => b.Facts.Id, b => b.Available);
            var requested = candidates.ToDictionary(b => b.Facts.Id, _ => 0);
            var isShort = false;
            foreach (var (i, line) in medicine.OrderBy(l => l.Item.BatchId is null))
            {
                var available = line.BatchId is { } id ? left[id] : left.Values.Sum(q => (long)q);
                if (available < line.Quantity)
                {
                    shortages.Add(new FefoShortage(i.ToString(System.Globalization.CultureInfo.InvariantCulture), medicine.Key, line.Quantity, (int)Math.Min(available, int.MaxValue)));
                    isShort = true;
                }
                else if (line.BatchId is { } picked)
                {
                    left[picked] -= line.Quantity;
                    requested[picked] += line.Quantity;
                }
                else
                {
                    Take(candidates, left, line.Quantity);
                }
            }

            if (isShort)
            {
                continue;
            }

            var fefo = candidates.ToDictionary(b => b.Facts.Id, b => b.Available);
            Take(candidates, fefo, medicine.Sum(l => l.Item.Quantity));
            var isFefo = candidates.TrueForAll(b => fefo[b.Facts.Id] == left[b.Facts.Id]);
            picks.AddRange(candidates.Where(b => left[b.Facts.Id] < b.Available)
                .Select(b => new SupplierReturnPick(b, b.Available - left[b.Facts.Id], requested[b.Facts.Id], !isFefo && requested[b.Facts.Id] > 0)));
        }

        return new SupplierReturnPlan(picks, [.. shortages.OrderBy(s => int.Parse(s.LineKey, System.Globalization.CultureInfo.InvariantCulture))]);
    }

    private static void Take(List<BatchStock> candidates, Dictionary<Guid, int> left, int quantity)
    {
        foreach (var batch in candidates)
        {
            var take = Math.Min(quantity, left[batch.Facts.Id]);
            left[batch.Facts.Id] -= take;
            quantity -= take;
        }
    }
}
