namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>
/// Who changes stock, where and when. Get it from <see cref="IInventoryLedger.PrepareAsync"/> before opening the
/// transaction. Use <see cref="At"/>, <see cref="BusinessDate"/> and <see cref="BranchCode"/> for the document too, so the
/// document, its number and its movements always agree, also around midnight.
/// </summary>
/// <param name="BranchCode">Prefix of document numbers.</param>
/// <param name="BusinessDate">Date of <paramref name="At"/> in the time zone of the branch (BR-G-23).</param>
/// <param name="DoNotSellThrough">Batches that expire on or before this date are not sold: the business date plus the do-not-sell window (BR-04-001).</param>
public sealed record StockContext(
    Guid OrganizationId, Guid BranchId, string BranchCode, Guid UserId, string CorrelationId, DateTimeOffset At, DateOnly BusinessDate, DateOnly DoNotSellThrough);
