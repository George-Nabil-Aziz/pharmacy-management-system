namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>What a batch is worth now (BR-09-008).</summary>
/// <param name="Class"><c>Sellable</c>, <c>DoNotSellWindow</c>, <c>Expired</c> or <c>Quarantined</c>, by the rule that sales use (BR-04-001).</param>
/// <param name="Reserved">Part of <paramref name="OnHand"/>; it does not change the value.</param>
/// <param name="Value">On hand × unit cost, rounded to 2 decimals.</param>
/// <param name="PackPrice">The own price of the batch per pack; null when the price of the medicine applies.</param>
public sealed record BatchOnHand(
    Guid BatchId, Guid MedicineId, string BatchNumber, DateOnly ExpiryDate, string Class, int OnHand, int Reserved, decimal UnitCost, decimal Value, decimal? PackPrice);

/// <summary>The present stock of a branch for reports. Show it only to holders of <c>reports.inventory.read</c>, because it contains costs.</summary>
public interface IStockOnHand
{
    /// <summary>Every batch with stock, the first to expire first.</summary>
    Task<IReadOnlyList<BatchOnHand>> GetAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken);
}
