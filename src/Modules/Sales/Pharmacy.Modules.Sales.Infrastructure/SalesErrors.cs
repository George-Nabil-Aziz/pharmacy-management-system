using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure;

/// <summary>Errors of selling (SPEC-06 §12).</summary>
internal static class SalesErrors
{
    public static readonly Error DiscountNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to give a discount.", ErrorKind.Forbidden);
    public static readonly Error BarcodeNotFound = new("SALES.BARCODE_NOT_FOUND", "No medicine has this barcode.", ErrorKind.NotFound);
    public static readonly Error EmptySale = new("SALES.EMPTY_SALE", "The cart is empty.", ErrorKind.Unprocessable);
    public static readonly Error InvalidQuantity = new("SALES.INVALID_QUANTITY", "The quantity is not possible.", ErrorKind.Unprocessable);
    public static readonly Error MedicineNotSellable = new("SALES.MEDICINE_NOT_SELLABLE", "The medicine cannot be sold.", ErrorKind.Unprocessable);
    public static readonly Error SplitPackNotAllowed = new("SALES.SPLIT_PACK_NOT_ALLOWED", "This medicine is sold in whole packs only.", ErrorKind.Unprocessable);
    public static readonly Error DiscountLimitExceeded = new("SALES.DISCOUNT_LIMIT_EXCEEDED", "The discount is above your limit. A manager must approve it.", ErrorKind.Unprocessable);
    public static readonly Error OverrideInvalid = new("SALES.OVERRIDE_INVALID", "The manager approval does not cover this discount or is no longer valid.", ErrorKind.Unprocessable);
    public static readonly Error PrescriptionRequired = new("SALES.PRESCRIPTION_REQUIRED", "This medicine is sold only with a prescription.", ErrorKind.Unprocessable);
    public static readonly Error ControlledDispenseForbidden = new("SALES.CONTROLLED_DISPENSE_FORBIDDEN", "A controlled medicine needs a verified prescription and a pharmacist.", ErrorKind.Forbidden);
    public static readonly Error SaleNotFound = new("COMMON.NOT_FOUND", "The sale was not found.", ErrorKind.NotFound);

    public static readonly Error VoidNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to void a sale. A manager can approve it.", ErrorKind.Forbidden);
    public static readonly Error ApprovalInvalid = OverrideInvalid with { Message = "The manager approval is for something else or no longer valid." };
    public static readonly Error NotEnoughCash = new("SALES.REFUND_EXCEEDS_CASH_AVAILABLE", "There is not that much cash in the drawer.", ErrorKind.Unprocessable);

    /// <summary>409 with the reason: <c>NotCompleted</c>, <c>OtherBusinessDate</c>, <c>CashSessionClosed</c> or <c>HasReturns</c>.</summary>
    public static Error NotVoidable(string reason)
        => new("SALES.SALE_NOT_VOIDABLE", "This sale can no longer be voided.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["reason"] = reason });

    /// <summary>409 with the current quote, so that the POS can show the new prices.</summary>
    public static Error PriceMismatch(Pricing.Quote quote)
        => new("SALES.PRICE_MISMATCH", "The total has changed.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["quote"] = quote });
}
