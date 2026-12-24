namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>Stock of a medicine at a moment, valued at the cost of its batches. Each batch is rounded to 2 decimals.</summary>
public sealed record MedicineValuation(Guid MedicineId, long OnHand, decimal Value);

/// <summary>Stock and value of a medicine at the end of a business date, each unit in one group. Near expiry means that it could still be sold.</summary>
public sealed record ValuationSnapshot(
    DateOnly BusinessDate, Guid MedicineId, int SellableQty, decimal SellableValue, int NearExpiryQty, decimal NearExpiryValue, int ExpiredQty, decimal ExpiredValue, int QuarantinedQty, decimal QuarantinedValue);

/// <summary>Stock values for reports. Show them only to holders of <c>reports.inventory.read</c>.</summary>
public interface IInventoryValuation
{
    /// <summary>The stock as it was at <paramref name="asOf"/>, from the ledger.</summary>
    Task<IReadOnlyList<MedicineValuation>> GetAsOfAsync(Guid organizationId, Guid branchId, DateTimeOffset asOf, CancellationToken cancellationToken);

    /// <summary>The nightly snapshots of these business dates, both included.</summary>
    Task<IReadOnlyList<ValuationSnapshot>> GetSnapshotsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}
