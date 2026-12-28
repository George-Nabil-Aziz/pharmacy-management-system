using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payments;

/// <summary>Business refusals of supplier payments (SPEC-05 §12). Field errors are in <see cref="PaymentInput"/>.</summary>
internal static class PaymentErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The supplier payment was not found.", ErrorKind.NotFound);
    public static readonly Error AlreadyReversed = new("PROCUREMENT.PAYMENT_ALREADY_REVERSED", "The payment was already reversed.", ErrorKind.Conflict);
    public static readonly Error MethodDetailsRequired = new("PROCUREMENT.PAYMENT_METHOD_DETAILS_REQUIRED", "The details of the bank transfer or cheque are missing or not valid.", ErrorKind.Unprocessable);
    public static readonly Error InvoiceInvalid = new("PROCUREMENT.ALLOCATION_INVOICE_INVALID", "The invoice is not an open invoice of this supplier in this branch.", ErrorKind.Unprocessable);
    public static readonly Error ExceedsOutstanding = new("PROCUREMENT.ALLOCATION_EXCEEDS_OUTSTANDING", "More than the open amount of the invoice.", ErrorKind.Unprocessable);
    public static readonly Error ExceedsPayment = new("PROCUREMENT.ALLOCATION_EXCEEDS_PAYMENT", "The invoices get more than is left of the payment.", ErrorKind.Unprocessable);
}
