using System.Data.Common;

namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>A batch of a supplier that can go back, also when it has expired or is quarantined (BR-04-010).</summary>
/// <param name="State"><c>Quarantined</c>, <c>Expired</c> or <c>DoNotSellWindow</c>; null for a batch that may still be sold.</param>
/// <param name="Available">On hand without what is reserved, in base units.</param>
/// <param name="UnitCost">Per base unit.</param>
public sealed record ReturnableBatch(Guid BatchId, Guid MedicineId, string BatchNumber, DateOnly ExpiryDate, string? State, int Available, decimal UnitCost);

/// <param name="Quantity">Base units.</param>
/// <param name="BatchId">The batch the user picked, which must cover the line; null for the first to expire.</param>
public sealed record SupplierReturnRequest(Guid MedicineId, int Quantity, Guid? BatchId);

/// <summary>What a return holds of one batch.</summary>
/// <param name="IsManual">Picked by the user, and not what the first-expired rule takes.</param>
public sealed record ReservedBatch(Guid BatchId, Guid MedicineId, int Quantity, decimal UnitCost, bool IsManual);

/// <param name="Batches">Each batch once, by medicine in the order of the lines, and then the first to expire first. Empty after a failure.</param>
/// <param name="Shortages">The lines that ask for too much; the key is their position, from 0.</param>
public sealed record ReservationResult(IReadOnlyList<ReservedBatch> Batches, IReadOnlyList<StockShortage> Shortages, StockFailure? Failure);

public sealed record BatchLabel(string BatchNumber, DateOnly ExpiryDate);

/// <summary>
/// Stock for returns to suppliers (US-05-16, US-05-17). A draft holds its quantities, so nobody can sell, write off or take
/// them back meanwhile; the posting takes exactly these. The methods with a transaction work in it and never commit. They
/// follow the lock order of <see cref="IInventoryLedger"/>: lock the return first, then make <b>one</b> of these calls.
/// </summary>
public interface ISupplierReturnStock
{
    /// <summary>The batches of the supplier with available stock, the first to expire first.</summary>
    /// <param name="medicineId">Null for every medicine.</param>
    /// <param name="expiresThrough">Only batches that expire until this date.</param>
    /// <param name="returnId">What this draft holds counts as available, because an edit gives it back first.</param>
    Task<IReadOnlyList<ReturnableBatch>> FindAsync(StockContext context, Guid supplierId, Guid? medicineId, DateOnly? expiresThrough, Guid? returnId, CancellationToken cancellationToken);

    /// <summary>Replaces what the draft holds. Nothing has changed after a failure, when the caller rolls back.</summary>
    /// <param name="mayOverrideFefo">The user holds <c>inventory.batches.override-fefo</c>. Without it a line may name a batch only when the draft holds it so already, or when all lines together take what the first-expired rule would take.</param>
    Task<ReservationResult> ReserveAsync(
        DbTransaction transaction, StockContext context, Guid returnId, Guid supplierId, IReadOnlyList<SupplierReturnRequest> lines, bool mayOverrideFefo, CancellationToken cancellationToken);

    /// <summary>Gives everything back that the draft holds.</summary>
    Task ReleaseAsync(DbTransaction transaction, StockContext context, Guid returnId, CancellationToken cancellationToken);

    /// <summary>Takes the reserved stock out. The lines must be exactly what the return holds. Null when it is done.</summary>
    Task<StockFailure?> IssueAsync(DbTransaction transaction, StockContext context, Guid returnId, IReadOnlyList<BatchQuantity> lines, CancellationToken cancellationToken);

    /// <summary>Number and expiry date of batches as they are now: a typing mistake can still be corrected while a draft holds the batch.</summary>
    Task<IReadOnlyDictionary<Guid, BatchLabel>> GetLabelsAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken);
}
