namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>Everything the stock ledger recorded on one business date with one type of movement.</summary>
/// <param name="Quantity">Base units; negative when stock left.</param>
/// <param name="Value">Quantity × unit cost, each movement rounded to 2 decimals; with the sign of the quantity.</param>
public sealed record MovementDay(DateOnly BusinessDate, string Type, long Quantity, decimal Value);

/// <param name="DocumentNumber">Null when the document is of another module or has no number.</param>
public sealed record StockMovementItem(
    DateOnly BusinessDate, string Type, Guid MedicineId, Guid BatchId, string BatchNumber, int Quantity, decimal UnitCost, decimal Value, string DocumentType, Guid DocumentId, string? DocumentNumber);

/// <summary>
/// The stock ledger for reports; both dates are included. Movements never change and are never dated back, so the past always gives the
/// same figures. Show costs only to holders of <c>reports.inventory.read</c> or <c>reports.finance.read</c>.
/// </summary>
public interface IStockHistory
{
    Task<IReadOnlyList<MovementDay>> GetDaysAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <param name="types">For example <c>WriteOffDamaged</c>.</param>
    Task<IReadOnlyList<StockMovementItem>> GetMovementsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, IReadOnlyCollection<string> types, CancellationToken cancellationToken);

    /// <summary>
    /// Every batch with stock at the end of a business date, the first to expire first. Whether a batch was quarantined then is not known
    /// (OD-09-04), so <see cref="BatchOnHand.Class"/> is <c>Expired</c> or <c>Sellable</c> only; nothing was reserved.
    /// </summary>
    Task<IReadOnlyList<BatchOnHand>> GetAsOfAsync(Guid organizationId, Guid branchId, DateOnly date, CancellationToken cancellationToken);

    /// <summary>The business dates with movements that were recorded since this moment.</summary>
    Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, string timeZone, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>How many medicines are below their reorder level now, as on the page of low stock.</summary>
    Task<int> CountLowStockAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken);
}
