namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>How much of a posted receipt, or of one of its lines, posted supplier invoices contain (FR-05-038).</summary>
public static class InvoicingStatus
{
    public const string NotInvoiced = "NotInvoiced";
    public const string PartiallyInvoiced = "PartiallyInvoiced";
    public const string FullyInvoiced = "FullyInvoiced";

    /// <summary>Null when there is nothing to invoice, because every pack was free.</summary>
    public static string? Of(long invoicedPacks, long paidPacks)
        => paidPacks == 0 ? null : invoicedPacks == 0 ? NotInvoiced : invoicedPacks < paidPacks ? PartiallyInvoiced : FullyInvoiced;
}
