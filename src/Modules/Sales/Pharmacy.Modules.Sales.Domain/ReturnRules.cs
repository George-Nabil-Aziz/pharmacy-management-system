using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Sales.Domain;

/// <summary>What was sold and already returned of one sale line, in base units.</summary>
/// <param name="ReturnedAmount">Refunds of all returns that were not rejected, waiting ones included; the same for <paramref name="ReturnedTax"/>.</param>
public sealed record SoldLine(int Quantity, decimal Total, decimal Tax, int ReturnedQuantity, decimal ReturnedAmount, decimal ReturnedTax);

public sealed record RefundShare(decimal Amount, decimal Tax);

/// <summary>What is left to return of the batch of a sale line.</summary>
public sealed record ReturnableBatch(Guid AllocationId, DateOnly ExpiryDate, int Quantity);

/// <summary>What the customer paid with one payment.</summary>
public sealed record PaidWith(string Method, decimal Amount, string? CardLast4 = null);

/// <param name="TerminalReference">Card only: the reference of the refund on the terminal.</param>
public sealed record Refund(string? Method, decimal? Amount, string? TerminalReference = null);

/// <param name="CardLast4">The card it goes back to.</param>
public sealed record SuggestedRefund(string Method, decimal Amount, string? CardLast4);

/// <param name="Amount">What was paid with the card and not refunded yet; 0 when nothing is left.</param>
public sealed record RefundableCard(decimal Amount, string? CardLast4);

/// <summary>Quantities, amounts and refund methods of a sales return (US-06-21 to US-06-23).</summary>
public static class ReturnRules
{
    private const int MaxCards = 3;

    /// <summary>
    /// The refund of a quantity: its share of what was paid for the line, discounts and tax included. The return that brings back
    /// the last unit gets exactly what is left (BR-06-021), and no earlier one gets more than that, so the refunds of a line add
    /// up to what was paid and never exceed it. The amount also leaves enough for the tax that is left, or many small returns,
    /// each rounded up, would end with more tax than money.
    /// </summary>
    public static RefundShare Refund(SoldLine line, int quantity)
    {
        ArgumentNullException.ThrowIfNull(line);
        var (amountLeft, taxLeft) = (line.Total - line.ReturnedAmount, line.Tax - line.ReturnedTax);
        if (line.ReturnedQuantity + quantity == line.Quantity)
        {
            return new RefundShare(amountLeft, taxLeft);
        }

        var tax = Math.Min(taxLeft, Round(line.Tax * quantity / line.Quantity));
        return new RefundShare(Math.Min(Round(line.Total * quantity / line.Quantity), amountLeft - (taxLeft - tax)), tax);
    }

    /// <summary>
    /// Divides the refund of a line over the batches it comes back to. Rounding moves from one batch to the next, so no part is
    /// negative and the parts add up to the refund. Net and tax are divided separately, so no part has more tax than amount.
    /// </summary>
    public static IReadOnlyList<RefundShare> Split(RefundShare refund, IReadOnlyList<int> quantities)
    {
        ArgumentNullException.ThrowIfNull(refund);
        ArgumentNullException.ThrowIfNull(quantities);
        var (parts, total, before) = (new List<RefundShare>(quantities.Count), quantities.Sum(), 0);
        foreach (var quantity in quantities)
        {
            var (from, to) = (before, before + quantity);
            var tax = Part(refund.Tax);
            parts.Add(new RefundShare(Part(refund.Amount - refund.Tax) + tax, tax));
            before = to;

            decimal Part(decimal amount) => Round(amount * to / total) - Round(amount * from / total);
        }

        return parts;
    }

    /// <summary>Takes a quantity from the batches with the latest expiry first; null when there is not enough left (SPEC-06 §13 case 11).</summary>
    public static IReadOnlyList<(Guid AllocationId, int Quantity)>? TakeLatestExpiryFirst(IEnumerable<ReturnableBatch> batches, int quantity)
    {
        var taken = new List<(Guid, int)>();
        foreach (var batch in batches.OrderByDescending(b => b.ExpiryDate).ThenBy(b => b.AllocationId))
        {
            if (Math.Min(quantity, batch.Quantity) is > 0 and var take)
            {
                taken.Add((batch.AllocationId, take));
                quantity -= take;
            }
        }

        return quantity == 0 ? taken : null;
    }

    /// <summary>The refund by the methods of the sale: cash first, then the cards in their order, each up to what is left of it (FR-06-050).</summary>
    /// <param name="refunded">Earlier refunds by method. Cards were filled in the same order. All refunds together never exceed the payments, so there is always enough left.</param>
    public static IReadOnlyList<SuggestedRefund> Suggest(decimal total, IReadOnlyList<PaidWith> payments, IReadOnlyDictionary<string, decimal> refunded)
    {
        ArgumentNullException.ThrowIfNull(refunded);
        var suggested = new List<SuggestedRefund>();
        var before = refunded.ToDictionary();
        foreach (var payment in payments.OrderBy(p => p.Method != PaymentRules.Cash))
        {
            var used = Math.Min(payment.Amount, before.GetValueOrDefault(payment.Method));
            before[payment.Method] = before.GetValueOrDefault(payment.Method) - used;
            if (Math.Min(total, payment.Amount - used) is > 0 and var amount)
            {
                suggested.Add(new SuggestedRefund(payment.Method, amount, payment.CardLast4));
                total -= amount;
            }
        }

        return suggested;
    }

    /// <summary>Every card of the sale in the order of the payments, with what can still go back to it: a terminal refuses more than the card paid.</summary>
    /// <param name="refunded">As for <see cref="Suggest"/>.</param>
    public static IReadOnlyList<RefundableCard> CardsLeft(IReadOnlyList<PaidWith> payments, IReadOnlyDictionary<string, decimal> refunded)
    {
        ArgumentNullException.ThrowIfNull(refunded);
        var (cards, before) = (new List<RefundableCard>(), refunded.GetValueOrDefault(PaymentRules.Card));
        foreach (var payment in payments.Where(p => p.Method == PaymentRules.Card))
        {
            var used = Math.Min(payment.Amount, before);
            before -= used;
            cards.Add(new RefundableCard(payment.Amount - used, payment.CardLast4));
        }

        return cards;
    }

    /// <summary>True when more goes to a method than was paid with it and not refunded yet; that needs an approval (FR-06-052).</summary>
    public static bool IsOtherMethod(IReadOnlyList<Refund> refunds, IReadOnlyList<PaidWith> payments, IReadOnlyDictionary<string, decimal> refunded)
        => refunds.GroupBy(r => r.Method!).Any(g => g.Sum(r => r.Amount!.Value) > payments.Where(p => p.Method == g.Key).Sum(p => p.Amount) - refunded.GetValueOrDefault(g.Key));

    /// <summary>Why a second person must approve the return; empty when nobody has to (BR-06-022).</summary>
    /// <param name="otherReturnsTotal">Refunds of the other returns of the sale that were not rejected; the limit is for all of them together.</param>
    public static IReadOnlyList<string> ApprovalReasons(decimal refundTotal, decimal otherReturnsTotal, decimal threshold, bool outOfWindow, bool hasControlledMedicine)
    {
        var reasons = new List<string>();
        if (refundTotal + otherReturnsTotal > threshold) reasons.Add("AmountAboveThreshold");
        if (outOfWindow) reasons.Add("OutsideWindow");
        if (hasControlledMedicine) reasons.Add("ControlledMedicine");
        return reasons;
    }

    /// <summary>What is wrong with the refunds on their own, or null (VR-06-019, VR-06-034).</summary>
    public static Error? Check(IReadOnlyList<Refund?> refunds, decimal total)
    {
        ArgumentNullException.ThrowIfNull(refunds);
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < refunds.Count; i++)
        {
            if (refunds[i]?.Method is not (PaymentRules.Cash or PaymentRules.Card)) errors[$"refunds[{i}].method"] = ["COMMON.VALUE_INVALID"];
            if (refunds[i]?.Amount is not { } amount || amount <= 0 || amount > total || Round(amount) != amount) errors[$"refunds[{i}].amount"] = ["SALES.AMOUNT_INVALID"];
            if (refunds[i] is { Method: PaymentRules.Card, TerminalReference: { } reference } && !string.IsNullOrWhiteSpace(reference) && !PaymentRules.IsReference(reference))
            {
                errors[$"refunds[{i}].terminalReference"] = ["SALES.CARD_REFERENCE_INVALID"];
            }
        }

        if (refunds.Count(r => r?.Method == PaymentRules.Cash) > 1 || refunds.Count(r => r?.Method == PaymentRules.Card) > MaxCards)
        {
            errors["refunds"] = ["SALES.TOO_MANY_PAYMENTS"];
        }
        else if (errors.Count == 0 && refunds.Sum(r => r!.Amount!.Value) != total)
        {
            errors["refunds"] = ["SALES.REFUND_TOTAL_INVALID"];
        }

        return errors.Count > 0 ? new Error("COMMON.VALIDATION_FAILED", "A refund is not valid.", ErrorKind.Validation, errors)
            : refunds.Any(r => r!.Method == PaymentRules.Card && string.IsNullOrWhiteSpace(r.TerminalReference)) ? PaymentRules.ReferenceRequired : null;
    }

    private static decimal Round(decimal amount) => Money.Of(amount).RoundToDocument().Amount;
}
