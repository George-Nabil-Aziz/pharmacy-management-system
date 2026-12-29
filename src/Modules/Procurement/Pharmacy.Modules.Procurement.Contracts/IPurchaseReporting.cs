namespace Pharmacy.Modules.Procurement.Contracts;

/// <summary>What was bought from one supplier of one medicine on one business date, at the cost of the batches and without tax.</summary>
/// <param name="ReceivedQuantity">Base units, with free ones.</param>
/// <param name="Reversed">Of receipts that were reversed, on the date of the reversal; positive.</param>
/// <param name="Returned">Of returns to the supplier; positive.</param>
public sealed record PurchaseDay(
    DateOnly BusinessDate, Guid SupplierId, string SupplierCode, string? SupplierNameAr, string? SupplierNameEn, Guid MedicineId,
    long ReceivedQuantity, decimal Received, long ReversedQuantity, decimal Reversed, long ReturnedQuantity, decimal Returned);

/// <param name="Amount">Payments of the date minus those reversed on it.</param>
public sealed record SupplierPaymentDay(DateOnly BusinessDate, string Method, decimal Amount);

/// <summary>Tax on posted supplier invoices with one rate, minus the invoices cancelled in the period.</summary>
/// <param name="Net">Of the lines, before a discount on the whole invoice.</param>
public sealed record InputTax(decimal RatePercent, decimal Net, decimal Tax);

/// <summary>Purchases of a branch for reports; both dates are included. Show it only to holders of <c>reports.finance.read</c>.</summary>
public interface IPurchaseReporting
{
    /// <param name="timeZone">Of the branch; it decides on which date a receipt was reversed.</param>
    Task<IReadOnlyList<PurchaseDay>> GetPurchasesAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyList<SupplierPaymentDay>> GetPaymentsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyList<InputTax>> GetInputTaxAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>The business dates whose purchases or payments changed since this moment. A payment can be dated back.</summary>
    Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, string timeZone, DateTimeOffset since, CancellationToken cancellationToken);
}
