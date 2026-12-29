using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <summary>Business refusals of purchase orders and of receiving against them (SPEC-05 §12). Field errors are in <see cref="PurchaseOrderInput"/>.</summary>
internal static class PurchaseOrderErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The purchase order was not found.", ErrorKind.NotFound);
    public static readonly Error NoLines = new("PROCUREMENT.PURCHASE_ORDER_NO_LINES", "The purchase order has no lines.", ErrorKind.Unprocessable);
    public static readonly Error SelfApproval = new("PROCUREMENT.SELF_APPROVAL_NOT_ALLOWED", "Another person has to approve your order.", ErrorKind.Forbidden);
    public static readonly Error HasReceipts = new("PROCUREMENT.PURCHASE_ORDER_HAS_RECEIPTS", "Goods of this order were received, so it can only be closed.", ErrorKind.Unprocessable);
    public static readonly Error NotReceivable = new("PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE", "Goods are received only for an approved order that is still open.", ErrorKind.Conflict);
    public static readonly Error Mismatch = new("PROCUREMENT.PURCHASE_ORDER_MISMATCH", "The purchase order belongs to another supplier or branch.", ErrorKind.Unprocessable);
    public static readonly Error LineMismatch = new("PROCUREMENT.PURCHASE_ORDER_LINE_MISMATCH", "This medicine is not in the purchase order.", ErrorKind.Unprocessable);
    public static readonly Error OverReceipt = new("PROCUREMENT.OVER_RECEIPT_TOLERANCE_EXCEEDED", "More packs than ordered.", ErrorKind.Unprocessable);

    public static readonly Error NotSuggested = new("PROCUREMENT.MEDICINE_NOT_SUGGESTED", "This medicine does not need to be ordered any more.", ErrorKind.Conflict);

    public static Error InvalidTransition(string status)
        => new("PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION", "The purchase order is not in a state that allows this.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["status"] = status });

    /// <param name="credit">Null for a user who may not see what the pharmacy owes its suppliers.</param>
    public static Error CreditLimit(bool canBeAcknowledged, CreditCheck? credit) => new(
        canBeAcknowledged ? "PROCUREMENT.CREDIT_LIMIT_ACKNOWLEDGEMENT_REQUIRED" : "PROCUREMENT.CREDIT_LIMIT_EXCEEDED", "The order exceeds the credit limit of the supplier.", ErrorKind.Unprocessable,
        Extensions: credit is null ? null : new Dictionary<string, object?> { ["credit"] = credit });
}

/// <summary>FR-05-030: what the pharmacy would owe the supplier when everything ordered arrives.</summary>
/// <param name="OpenOrders">Of all branches: what is approved and not received yet.</param>
internal sealed record CreditCheck(decimal Balance, decimal OpenOrders, decimal Order, decimal Projected, decimal Limit);
