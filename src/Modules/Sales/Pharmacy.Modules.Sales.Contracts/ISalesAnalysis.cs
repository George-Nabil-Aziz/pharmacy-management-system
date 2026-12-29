namespace Pharmacy.Modules.Sales.Contracts;

/// <summary>What was sold in one group, without tax. Voided sales are not in it; returns count in the group and on the date of their completion.</summary>
/// <param name="Name">Only of a cashier, as it was at the last document.</param>
/// <param name="Quantity">Sold base units, before returns.</param>
/// <param name="SaleCount">Sales with something of the group. A sale can be in several groups of medicines.</param>
public sealed record SalesGroup<TKey>(TKey Key, string? Name, long Quantity, int SaleCount, decimal GrossSales, decimal Discounts, decimal SalesReturns);

/// <param name="Amount">Without tax.</param>
/// <param name="Disposition"><c>PendingInspection</c>, <c>Restocked</c> or <c>Discarded</c>.</param>
public sealed record ReturnedItem(Guid MedicineId, string BatchNumber, int Quantity, decimal Amount, decimal Tax, string Disposition);

/// <param name="Number">Of the return.</param>
/// <param name="ApprovedByName">Null when no second person was needed.</param>
/// <param name="Refunds">Every method; positive.</param>
public sealed record CompletedReturn(
    Guid Id, string Number, DateOnly BusinessDate, Guid SaleId, string InvoiceNumber, DateOnly SaleBusinessDate, string Reason, string CompletedByName, string? ApprovedByName,
    IReadOnlyList<ReturnedItem> Items, IReadOnlyList<MethodAmounts> Refunds);

/// <summary>Tax of the sales and returns with one category and rate, as they were at the sale.</summary>
public sealed record SalesTax(string TaxCategoryCode, decimal RatePercent, decimal NetSales, decimal Tax, decimal ReturnedNet, decimal ReturnedTax);

/// <summary>A returned item that was thrown away: its cost is lost (BR-09-005).</summary>
/// <param name="BusinessDate">Of the inspection.</param>
/// <param name="Cost">Positive.</param>
public sealed record DiscardedItem(DateOnly BusinessDate, Guid MedicineId, Guid BatchId, string BatchNumber, int Quantity, decimal UnitCost, decimal Cost, Guid ReturnId, string ReturnNumber);

/// <param name="Cash">Opening floats plus the movements so far.</param>
/// <param name="OwnIsOpen">The user has an open session, which is not in the other two figures.</param>
public sealed record OpenCash(int SessionCount, decimal Cash, bool OwnIsOpen);

/// <summary>More figures of a branch for reports. Both dates are included; everything means the same as in <see cref="ISalesReporting"/>.</summary>
public interface ISalesAnalysis
{
    /// <summary>A sale belongs to its cashier, a return to the owner of the drawer that paid the refund.</summary>
    Task<IReadOnlyList<SalesGroup<Guid>>> GetByCashierAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <param name="groups">The group of each medicine, for example its category. Null: every medicine is its own group.</param>
    Task<IReadOnlyList<SalesGroup<Guid>>> GetByMedicineAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, IReadOnlyDictionary<Guid, Guid>? groups, CancellationToken cancellationToken);

    /// <summary>By the hour on the wall of the branch, 0 to 23. Hours without anything are missing.</summary>
    Task<IReadOnlyList<SalesGroup<int>>> GetByHourAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>In the order of their completion.</summary>
    Task<IReadOnlyList<CompletedReturn>> GetReturnsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyList<SalesTax>> GetTaxesAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>Contains costs: show it only to holders of <c>reports.finance.read</c>.</summary>
    Task<IReadOnlyList<DiscardedItem>> GetDiscardedAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <param name="exceptUserId">The own session of this user is left out: nobody may know the expected cash of the drawer they still have to count.</param>
    Task<OpenCash> GetOpenCashAsync(Guid organizationId, Guid branchId, Guid exceptUserId, CancellationToken cancellationToken);

    /// <summary>The last business date on which each medicine was sold in the branch, however long ago. One that was never sold is missing.</summary>
    Task<IReadOnlyDictionary<Guid, DateOnly>> GetLastSaleDatesAsync(Guid organizationId, Guid branchId, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken);

    /// <summary>The business dates whose figures changed since this moment: sales, voids, returns, inspections and closed cash sessions.</summary>
    Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, string timeZone, DateTimeOffset since, CancellationToken cancellationToken);
}
