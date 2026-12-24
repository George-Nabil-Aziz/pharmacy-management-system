using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Sales.Domain;

/// <summary>A payment as the POS sends it.</summary>
/// <param name="Method"><c>Cash</c> or <c>Card</c>. The card was charged on a separate terminal before.</param>
/// <param name="Amount">Card only.</param>
/// <param name="TenderedAmount">Cash only: what the customer handed over.</param>
/// <param name="TerminalReference">Card only. The card number is never entered.</param>
public sealed record Payment(string? Method, decimal? Amount, decimal? TenderedAmount, string? TerminalReference, string? CardLast4);

/// <param name="Amount">The part of the total it pays; for cash, what stays in the drawer.</param>
public sealed record SettledPayment(string Method, decimal Amount, decimal? TenderedAmount, decimal? ChangeAmount, string? TerminalReference, string? CardLast4);

/// <summary>Cash with change, cards, and both together (US-06-13).</summary>
public static class PaymentRules
{
    public const string Cash = "Cash";
    public const string Card = "Card";
    private const int MaxCards = 3;
    private const decimal MaxCash = 1_000_000m;
    private const decimal MaxCard = 100_000_000m;

    internal static readonly Error ReferenceRequired = new("SALES.CARD_REFERENCE_REQUIRED", "A card payment needs the reference of the terminal.", ErrorKind.Unprocessable);
    private static readonly Error Insufficient = new("SALES.PAYMENT_INSUFFICIENT", "The payments do not cover the total.", ErrorKind.Unprocessable);
    private static readonly Error ExceedsTotal = new("SALES.PAYMENT_EXCEEDS_TOTAL", "The card payments are higher than the total.", ErrorKind.Unprocessable);

    /// <summary>What is wrong with the payments on their own (VR-06-016, VR-06-019, VR-06-020), or null.</summary>
    public static Error? Check(IReadOnlyList<Payment?> payments)
    {
        ArgumentNullException.ThrowIfNull(payments);
        var errors = new Dictionary<string, string[]>();
        if (payments.Count(p => p?.Method == Cash) > 1 || payments.Count(p => p?.Method == Card) > MaxCards)
        {
            errors["payments"] = ["SALES.TOO_MANY_PAYMENTS"];
        }

        for (var i = 0; i < payments.Count; i++)
        {
            var payment = payments[i];
            if (payment?.Method is not (Cash or Card))
            {
                errors[$"payments[{i}].method"] = ["COMMON.VALUE_INVALID"];
            }
            else if (payment.Method == Cash)
            {
                if (!IsAmount(payment.TenderedAmount, MaxCash)) errors[$"payments[{i}].tenderedAmount"] = ["SALES.AMOUNT_INVALID"];
            }
            else
            {
                if (!IsAmount(payment.Amount, MaxCard)) errors[$"payments[{i}].amount"] = ["SALES.AMOUNT_INVALID"];
                if (!string.IsNullOrWhiteSpace(payment.TerminalReference) && !IsReference(payment.TerminalReference)) errors[$"payments[{i}].terminalReference"] = ["SALES.CARD_REFERENCE_INVALID"];
                if (payment.CardLast4 is { } last4 && (last4.Length != 4 || !last4.All(char.IsAsciiDigit))) errors[$"payments[{i}].cardLast4"] = ["SALES.CARD_LAST4_INVALID"];
            }
        }

        return errors.Count > 0 ? Invalid(errors)
            : payments.Any(p => p!.Method == Card && string.IsNullOrWhiteSpace(p.TerminalReference)) ? ReferenceRequired : null;
    }

    /// <summary>Divides the total over checked payments: cards pay their amount, cash the rest, and only cash gives change (BR-06-011).</summary>
    public static Result<IReadOnlyList<SettledPayment>> Settle(decimal total, IReadOnlyList<Payment> payments)
    {
        ArgumentNullException.ThrowIfNull(payments);
        var cashDue = total - payments.Where(p => p.Method == Card).Sum(p => p.Amount!.Value);
        var tendered = payments.FirstOrDefault(p => p.Method == Cash)?.TenderedAmount;
        var error = cashDue < 0 ? ExceedsTotal
            : (tendered ?? 0) < cashDue ? Insufficient
            : tendered is not null && cashDue == 0 ? Invalid(new() { [$"payments[{payments.ToList().FindIndex(p => p.Method == Cash)}].tenderedAmount"] = ["SALES.PAYMENT_NOT_NEEDED"] })
            : null;
        return error is not null
            ? Result<IReadOnlyList<SettledPayment>>.Failure(error)
            : Result<IReadOnlyList<SettledPayment>>.Success([.. payments.Select(p => p.Method == Cash
                ? new SettledPayment(Cash, cashDue, tendered, tendered - cashDue, null, null)
                : new SettledPayment(Card, p.Amount!.Value, null, null, p.TerminalReference, p.CardLast4))]);
    }

    private static bool IsAmount(decimal? amount, decimal max) => amount is { } value && value > 0 && value <= max && decimal.Round(value, 2) == value;

    internal static bool IsReference(string reference) => reference.Length is >= 4 and <= 40 && reference.All(char.IsAsciiLetterOrDigit);

    private static Error Invalid(Dictionary<string, string[]> fields) => new("COMMON.VALIDATION_FAILED", "A payment is not valid.", ErrorKind.Validation, fields);
}
