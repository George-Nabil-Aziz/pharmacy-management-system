namespace Pharmacy.Modules.Procurement.Contracts;

/// <summary>
/// What the pharmacy owes one supplier on a date. <see cref="Balance"/> is the sum of the ledger, and always
/// <see cref="OpeningBalance"/> + the five buckets − <see cref="UnappliedCredits"/> (RC-07).
/// </summary>
/// <param name="OpeningBalance">What was owed when the system started. It has no invoice, so it has no due date and is in no bucket.</param>
/// <param name="NotDue">Open amounts of invoices due on the date or later. The other buckets are by days past the due date.</param>
/// <param name="UnappliedCredits">What no invoice was paid with yet: payments, debit notes, and an opening balance that the supplier owed.</param>
public sealed record SupplierAgingRow(
    Guid SupplierId, string Code, string? NameAr, string? NameEn,
    decimal OpeningBalance, decimal NotDue, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90, decimal UnappliedCredits, decimal Balance);

public interface ISupplierAging
{
    /// <summary>One row for each supplier that has an open amount or credit on the date, by name.</summary>
    /// <param name="branchId">Null for all branches together.</param>
    Task<IReadOnlyList<SupplierAgingRow>> GetAsync(Guid organizationId, Guid? branchId, DateOnly asOf, CancellationToken cancellationToken);
}
