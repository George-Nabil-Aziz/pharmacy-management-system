using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>Business refusals of supplier invoices (SPEC-05 §12). Field errors are in <see cref="InvoiceInput"/>.</summary>
internal static class InvoiceErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The supplier invoice was not found.", ErrorKind.NotFound);
    public static readonly Error NotDraft = new("PROCUREMENT.INVOICE_NOT_DRAFT", "The supplier invoice was already posted or cancelled.", ErrorKind.Conflict);
    public static readonly Error NumberDuplicate = new("PROCUREMENT.SUPPLIER_INVOICE_NUMBER_DUPLICATE", "Another invoice of this supplier has this number.", ErrorKind.Conflict);
    public static readonly Error HasAllocations = new("PROCUREMENT.INVOICE_HAS_ALLOCATIONS", "The invoice is paid, fully or in part. Reverse the payment first.", ErrorKind.Conflict);
    public static readonly Error VarianceNotPermitted = new("PROCUREMENT.VARIANCE_APPROVAL_NOT_PERMITTED", "You may not post an invoice that differs from what was received.", ErrorKind.Forbidden);
    private static readonly Error ReceiptMismatch = new("PROCUREMENT.INVOICE_RECEIPT_MISMATCH", "A line does not belong to a posted receipt of this supplier in this branch.", ErrorKind.Unprocessable);
    private static readonly Error QuantityExceeded = new("PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED", "A line has more packs than were received and not invoiced yet.", ErrorKind.Unprocessable);

    /// <summary>With the result of the matching, so that the user sees what to approve.</summary>
    public static Error ApprovalRequired(InvoiceMatch match)
        => new("PROCUREMENT.INVOICE_VARIANCE_APPROVAL_REQUIRED", "The invoice differs from what was received. Give a reason to post it.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["match"] = match });

    /// <summary>The lines, in their order, that cannot be invoiced, with what is left of them as <c>remainingPacks</c>; null when all can.</summary>
    public static Error? Check(IEnumerable<(Guid ReceiptLineId, int Packs)> lines, IReadOnlyDictionary<Guid, InvoiceSource> sources)
    {
        var problems = new List<(string, Error)>();
        var left = new Dictionary<Guid, int>();
        foreach (var (i, (id, packs)) in lines.Index())
        {
            if (!sources.TryGetValue(id, out var source)) problems.Add(($"lines[{i}].goodsReceiptLineId", ReceiptMismatch));
            else if (packs > source.RemainingPacks)
            {
                problems.Add(($"lines[{i}].invoicedPacks", QuantityExceeded));
                left[id] = source.RemainingPacks;
            }
        }

        return ReceiptErrors.Combine(problems) is { } error ? error with { Extensions = new Dictionary<string, object?> { ["remainingPacks"] = left } } : null;
    }
}
