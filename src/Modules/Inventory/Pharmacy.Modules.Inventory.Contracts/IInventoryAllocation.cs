using System.Data.Common;

namespace Pharmacy.Modules.Inventory.Contracts;

/// <param name="LineKey">The caller's name of the line; it comes back in the result.</param>
/// <param name="Quantity">Base units.</param>
/// <param name="ExplicitBatchId">The batch the user picked. It must be sellable and cover the whole line.</param>
/// <param name="OverrideReason">Why the user picked another batch than the first to expire; stored in the audit log.</param>
public sealed record AllocationLine(string LineKey, Guid MedicineId, int Quantity, Guid? ExplicitBatchId = null, string? OverrideReason = null);

/// <summary>A quantity taken from one batch, with what the document has to keep about the batch.</summary>
/// <param name="UnitCost">Per base unit.</param>
/// <param name="SellingPriceOverride">Price per pack of this batch; it wins over every catalog price (BR-04-012).</param>
public sealed record BatchAllocation(Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int Quantity, decimal UnitCost, decimal? SellingPriceOverride, bool IsFefoOverride);

public sealed record AllocatedLine(string LineKey, Guid MedicineId, IReadOnlyList<BatchAllocation> Batches);

public sealed record StockShortage(string LineKey, Guid MedicineId, int Requested, int Sellable);

/// <param name="Lines">The lines that can be served, in their order.</param>
/// <param name="Shortages">The lines that cannot; then <paramref name="Failure"/> is <c>INVENTORY.INSUFFICIENT_STOCK</c>.</param>
/// <param name="Failure">Null only when every line is served.</param>
public sealed record AllocationResult(IReadOnlyList<AllocatedLine> Lines, IReadOnlyList<StockShortage> Shortages, StockFailure? Failure);

/// <summary>What can be sold of a medicine now, in base units.</summary>
/// <param name="NearestExpiry">Null when nothing can be sold.</param>
public sealed record SellableStock(int Quantity, DateOnly? NearestExpiry);

/// <summary>Chooses the batches of a sale by expiry date (FEFO). Expired, quarantined and do-not-sell stock is never chosen (BR-G-07).</summary>
public interface IInventoryAllocation
{
    /// <summary>
    /// Chooses batches for all lines of a sale and locks them until the transaction ends. Then post the chosen quantities with
    /// <see cref="IInventoryLedger.IssueAsync"/>. Call it once, with all lines; on a failure roll back.
    /// </summary>
    /// <param name="mayOverrideFefo">The user holds <c>inventory.batches.override-fefo</c>.</param>
    Task<AllocationResult> AllocateAsync(DbTransaction transaction, StockContext context, IReadOnlyList<AllocationLine> lines, bool mayOverrideFefo, CancellationToken cancellationToken);

    /// <summary>What <see cref="AllocateAsync"/> would answer now. Locks, waits for and reserves nothing.</summary>
    Task<AllocationResult> PreviewAsync(StockContext context, IReadOnlyList<AllocationLine> lines, bool mayOverrideFefo, CancellationToken cancellationToken);

    /// <summary>Sellable stock for display. Medicines without any are missing from the result.</summary>
    Task<IReadOnlyDictionary<Guid, SellableStock>> GetSellableAsync(StockContext context, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken);
}
