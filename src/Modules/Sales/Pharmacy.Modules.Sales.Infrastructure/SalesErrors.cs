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
    public static readonly Error PrescriptionNotDispensable = new("SALES.PRESCRIPTION_NOT_DISPENSABLE", "The prescription does not allow this line.", ErrorKind.Unprocessable);
    public static readonly Error PrescriptionQuantityExceeded = new("SALES.PRESCRIPTION_QUANTITY_EXCEEDED", "More would be dispensed than remains of the prescription.", ErrorKind.Unprocessable);
    public static readonly Error DispenseNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to dispense prescriptions.", ErrorKind.Forbidden);
    public static readonly Error SaleNotFound = new("COMMON.NOT_FOUND", "The sale was not found.", ErrorKind.NotFound);

    public static readonly Error SnapshotNotFound = new("COMMON.NOT_FOUND", "There is no invoice data for this document.", ErrorKind.NotFound);

    public static readonly Error NothingDispensed = new("PRESCRIPTIONS.NO_DISPENSING_RECORDS", "Nothing of this sale was dispensed for a prescription.", ErrorKind.Unprocessable);
    public static readonly Error VoidedNoLabels = new("PRESCRIPTIONS.INVALID_STATUS_TRANSITION", "The sale was voided.", ErrorKind.Conflict);

    public static readonly Error VoidNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to void a sale. A manager can approve it.", ErrorKind.Forbidden);
    public static readonly Error AcknowledgeNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to acknowledge an allergy alert. A pharmacist can do it.", ErrorKind.Forbidden);
    public static readonly Error ApprovalInvalid = OverrideInvalid with { Message = "The manager approval is for something else or no longer valid." };
    public static readonly Error NotEnoughCash = new("SALES.REFUND_EXCEEDS_CASH_AVAILABLE", "There is not that much cash in the drawer.", ErrorKind.Unprocessable);

    /// <summary>409 with the reason: <c>NotCompleted</c>, <c>OtherBusinessDate</c>, <c>CashSessionClosed</c> or <c>HasReturns</c>.</summary>
    public static Error NotVoidable(string reason)
        => new("SALES.SALE_NOT_VOIDABLE", "This sale can no longer be voided.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["reason"] = reason });

    public static readonly Error ReturnNotFound = new("COMMON.NOT_FOUND", "The return was not found.", ErrorKind.NotFound);
    public static readonly Error NotReturnable = new("SALES.SALE_NOT_RETURNABLE", "The sale is voided or completely returned.", ErrorKind.Conflict);
    public static readonly Error ReturnWindowExpired = new("SALES.RETURN_WINDOW_EXPIRED", "The return window has passed. A return needs a reason and an approval.", ErrorKind.Unprocessable);
    public static readonly Error RefundMethodNotAllowed = new("SALES.REFUND_METHOD_NOT_ALLOWED", "More goes to a payment method than was paid with it. A manager must approve it.", ErrorKind.Unprocessable);
    public static readonly Error ReturnNotPending = new("SALES.RETURN_NOT_PENDING", "The return is not waiting for an approval.", ErrorKind.Conflict);
    public static readonly Error ReturnNotCompleted = new("SALES.RETURN_NOT_COMPLETED", "The return is not completed.", ErrorKind.Conflict);
    public static readonly Error SelfApprovalNotAllowed = new("SALES.SELF_APPROVAL_NOT_ALLOWED", "Another person must decide about your return.", ErrorKind.Forbidden);
    public static readonly Error DispositionAlreadySet = new("SALES.DISPOSITION_ALREADY_SET", "This item was already inspected.", ErrorKind.Conflict);
    public static readonly Error InspectionNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to inspect returned items.", ErrorKind.Forbidden);

    /// <summary>422 with how many base units of the line, or of the chosen batch, can still be returned.</summary>
    public static Error ReturnQuantityExceeded(Guid saleLineId, int returnable)
        => new("SALES.RETURN_QUANTITY_EXCEEDED", "More is returned than was sold.", ErrorKind.Unprocessable,
            Extensions: new Dictionary<string, object?> { ["saleLineId"] = saleLineId, ["returnableQuantityBaseUnits"] = returnable });

    /// <summary>422 with the reason of Inventory: <c>Expired</c>, <c>DoNotSellWindow</c> or <c>Quarantined</c>.</summary>
    public static Error RestockNotAllowed(IReadOnlyDictionary<string, object?>? details)
        => new("SALES.RESTOCK_NOT_ALLOWED", "The batch may not be sold any more, so the item can only be discarded.", ErrorKind.Unprocessable, Extensions: details);

    /// <summary>409 with the current quote, so that the POS can show the new prices.</summary>
    public static Error PriceMismatch(Pricing.Quote quote)
        => new("SALES.PRICE_MISMATCH", "The total has changed.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["quote"] = quote });
}
