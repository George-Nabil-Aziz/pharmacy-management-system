namespace Pharmacy.Modules.Sales.Contracts;

/// <summary>
/// What was sold and taken back, without tax (SPEC-09 §6.2). Voided sales are not in it. A return counts on the business date
/// of its completion, and the cost of restocked goods on the date they were put back on the shelf (BR-09-005).
/// </summary>
/// <param name="GrossSales">Before discounts.</param>
/// <param name="CogsSold">Cost of the batches the goods came from, rounded for each batch of a line (BR-09-006).</param>
/// <param name="CogsRestocked">Positive.</param>
public sealed record SalesAmounts(decimal GrossSales, decimal Discounts, decimal SalesReturns, decimal CogsSold, decimal CogsRestocked);

/// <param name="Method"><c>Cash</c> or <c>Card</c>.</param>
/// <param name="Received">Without the change, for sales that were not voided.</param>
/// <param name="Refunded">Positive, for returns completed on this date.</param>
public sealed record MethodAmounts(string Method, decimal Received, decimal Refunded);

/// <summary>One business date. The amounts of the sales are without tax and mean the same as in <see cref="SalesAmounts"/>.</summary>
/// <param name="VoidCount">Sales voided on this date. They are in no other figure.</param>
/// <param name="ReturnCount">Returns completed on this date.</param>
/// <param name="Payments">Every method, also without any payment.</param>
public sealed record SalesDay(
    DateOnly BusinessDate, int SaleCount, decimal GrossSales, decimal Discounts, decimal SalesReturns, decimal TaxOnSales, decimal TaxReversed, int VoidCount, decimal VoidedAmount,
    IReadOnlyList<MethodAmounts> Payments, int ReturnCount);

/// <param name="BusinessDate">The date on which it was closed, in the time zone of the branch.</param>
/// <param name="Variance">Counted minus expected: negative when cash is missing.</param>
/// <param name="RefusedCounts">Counts before the closing that were refused because they differed too much and had no explanation.</param>
public sealed record ClosedCashSession(
    Guid Id, DateOnly BusinessDate, Guid CashierId, string CashierName, DateTimeOffset OpenedAt, DateTimeOffset ClosedAt, string ClosedByName, string ClosingType,
    decimal ExpectedCash, decimal CountedCash, decimal Variance, string? VarianceNote, int RefusedCounts);

/// <summary>
/// Figures of a branch for reports; both dates are included. Dates and medicines without any activity are missing from the
/// results. Show costs only to holders of <c>reports.finance.read</c>.
/// </summary>
public interface ISalesReporting
{
    Task<IReadOnlyList<SalesDay>> GetDaysAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<DateOnly, SalesAmounts>> GetAmountsByDayAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, SalesAmounts>> GetAmountsByMedicineAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>In the order in which they were closed.</summary>
    /// <param name="timeZone">Of the branch; it decides on which date a session was closed.</param>
    Task<IReadOnlyList<ClosedCashSession>> GetClosedCashSessionsAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}
