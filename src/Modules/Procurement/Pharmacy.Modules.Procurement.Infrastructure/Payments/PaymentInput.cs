using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payments;

public sealed record AllocationInput(Guid? SupplierInvoiceId, decimal? Amount);

/// <param name="Allocations">Invoices to pay. What they do not use stays with the supplier as credit; nothing is allocated by itself.</param>
public sealed record PaymentInput(
    Guid? SupplierId, DateOnly? PaymentDate, string? Method, decimal? Amount, string? BankReference, string? ChequeNumber, string? ChequeBankName, DateOnly? ChequeDueDate, string? Notes,
    IReadOnlyList<AllocationInput?>? Allocations)
{
    public const string Cash = "Cash";
    public const string BankTransfer = "BankTransfer";
    public const string Cheque = "Cheque";

    private const string DetailsRequired = "PROCUREMENT.PAYMENT_METHOD_DETAILS_REQUIRED";

    internal static bool IsMethod(string? method) => method is Cash or BankTransfer or Cheque;

    /// <summary>The checked and trimmed payment without details of another method, or every field error (VR-05-028, VR-05-029).</summary>
    internal Result<PaymentDraft> Validate(DateOnly businessDate)
    {
        var errors = new List<(string Field, string Code)>();
        void Check(bool ok, string field, string code)
        {
            if (!ok) errors.Add((field, code));
        }

        var (notes, bankReference, chequeNumber, chequeBank) = (Text.Clean(Notes), Text.Clean(BankReference), Text.Clean(ChequeNumber), Text.Clean(ChequeBankName));
        Check(SupplierId is not null, "supplierId", "COMMON.REQUIRED");
        Check(PaymentDate <= businessDate, "paymentDate", "PROCUREMENT.PAYMENT_DATE_INVALID");
        Check(IsMethod(Method), "method", "COMMON.INVALID_ENUM");
        Check(IsAmount(Amount), "amount", "PROCUREMENT.PAYMENT_AMOUNT_INVALID");
        Check(notes is null or { Length: <= 1000 }, "notes", "COMMON.TOO_LONG");
        if (Method == BankTransfer)
        {
            Check(bankReference is { Length: <= 100 }, "bankReference", DetailsRequired);
        }

        if (Method == Cheque)
        {
            Check(chequeNumber is { Length: <= 30 }, "chequeNumber", DetailsRequired);
            Check(chequeBank is { Length: >= 2 and <= 100 }, "chequeBankName", DetailsRequired);
            Check(ChequeDueDate is { } due && (PaymentDate is not { } paid || due.DayNumber - paid.DayNumber is >= -30 and <= 365), "chequeDueDate", DetailsRequired);
        }

        var allocations = ValidateAllocations(Allocations, errors);
        if (errors.Count > 0)
        {
            var refused = Errors.Validation([.. errors]);
            return Result<PaymentDraft>.Failure(errors.TrueForAll(e => e.Code == DetailsRequired) ? PaymentErrors.MethodDetailsRequired with { FieldErrors = refused.FieldErrors } : refused);
        }

        return Result<PaymentDraft>.Success(new PaymentDraft(SupplierId!.Value, PaymentDate!.Value, Method!, Amount!.Value, Method == BankTransfer ? bankReference : null, Method == Cheque ? chequeNumber : null,
            Method == Cheque ? chequeBank : null, Method == Cheque ? ChequeDueDate : null, notes, allocations));
    }

    /// <summary>The form of the allocations; whether the invoices can take them is decided under their lock.</summary>
    internal static IReadOnlyList<Allocation> ValidateAllocations(IReadOnlyList<AllocationInput?>? allocations, List<(string Field, string Code)> errors)
    {
        if (allocations is { Count: > 500 })
        {
            errors.Add(("allocations", "PROCUREMENT.LINE_LIMIT_EXCEEDED"));
            return [];
        }

        foreach (var (i, allocation) in (allocations ?? []).Index())
        {
            if (allocation?.SupplierInvoiceId is null) errors.Add(($"allocations[{i}].supplierInvoiceId", "COMMON.REQUIRED"));
            if (!IsAmount(allocation?.Amount)) errors.Add(($"allocations[{i}].amount", "PROCUREMENT.PAYMENT_AMOUNT_INVALID"));
        }

        return errors.Count > 0 ? [] : [.. (allocations ?? []).Select(a => new Allocation(a!.SupplierInvoiceId!.Value, a.Amount!.Value))];
    }

    private static bool IsAmount(decimal? amount) => amount is > 0 and <= 100_000_000 && decimal.Round(amount.Value, 2) == amount;
}

/// <summary>A checked <see cref="PaymentInput"/>.</summary>
internal sealed record PaymentDraft(
    Guid SupplierId, DateOnly PaymentDate, string Method, decimal Amount, string? BankReference, string? ChequeNumber, string? ChequeBankName, DateOnly? ChequeDueDate, string? Notes, IReadOnlyList<Allocation> Allocations);

internal sealed record Allocation(Guid InvoiceId, decimal Amount);
