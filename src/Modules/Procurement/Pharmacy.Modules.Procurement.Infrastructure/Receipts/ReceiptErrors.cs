using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <summary>Business refusals of goods receipts (SPEC-05 §12). Field errors are in <see cref="ReceiptInput"/>.</summary>
internal static class ReceiptErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The goods receipt was not found.", ErrorKind.NotFound);
    public static readonly Error MedicineNotFound = new("COMMON.NOT_FOUND", "A medicine was not found.", ErrorKind.NotFound);
    public static readonly Error NotDraft = new("PROCUREMENT.RECEIPT_NOT_DRAFT", "The goods receipt is not a draft any more.", ErrorKind.Conflict);
    public static readonly Error SupplierInactive = new("PROCUREMENT.SUPPLIER_INACTIVE", "The supplier is not active.", ErrorKind.Unprocessable);
    public static readonly Error MedicineInactive = new("PROCUREMENT.MEDICINE_INACTIVE", "An inactive medicine cannot be received.", ErrorKind.Unprocessable);
    public static readonly Error PurchaseOrderRequired = new("PROCUREMENT.PURCHASE_ORDER_REQUIRED", "Receiving without a purchase order is switched off.", ErrorKind.Unprocessable);
    public static readonly Error NoLines = new("PROCUREMENT.RECEIPT_NO_LINES", "The goods receipt has no lines.", ErrorKind.Unprocessable);
    public static readonly Error BatchExpired = new("PROCUREMENT.BATCH_EXPIRED", "Expired stock cannot be received.", ErrorKind.Unprocessable);
    public static readonly Error ExpiryConflict = new("PROCUREMENT.BATCH_EXPIRY_CONFLICT", "One batch number has two expiry dates.", ErrorKind.Unprocessable);

    /// <summary>Inventory refuses the same case with the same code; it checks again under its lock.</summary>
    public static readonly Error PackSizeChanged = new("INVENTORY.PACK_SIZE_CHANGED", "The pack size of a medicine changed after the draft was saved. Check the quantities and save it again.", ErrorKind.Conflict);

    /// <summary>One answer for problems of several lines: the code of the first one, and all of them in <c>errors</c>.</summary>
    public static Error? Combine(IReadOnlyCollection<(string Field, Error Error)> problems)
        => problems.Count == 0 ? null : problems.First().Error with
        {
            FieldErrors = problems.GroupBy(p => p.Field).ToDictionary(g => g.Key, g => g.Select(p => p.Error.Code).Distinct().ToArray()),
        };
}
