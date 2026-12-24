using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Tests;

public sealed class PaymentRulesTests
{
    private static Payment Cash(decimal? tendered) => new("Cash", null, tendered, null, null);

    private static Payment Card(decimal? amount, string? reference = "A1B2C3D4", string? last4 = null) => new("Card", amount, null, reference, last4);

    private static string? Refusal(decimal total, params Payment[] payments) => PaymentRules.Settle(total, payments).Error?.Code;

    private static string? FieldError(string field, params Payment?[] payments)
        => PaymentRules.Check(payments) is { Kind: ErrorKind.Validation } error ? error.FieldErrors!.GetValueOrDefault(field)?[0] : null;

    [Fact] // US-06-13-AC1, TS-06-074
    public void Cash_gives_change()
        => PaymentRules.Settle(261.59m, [Cash(300)]).Value!.Should().Equal(new SettledPayment("Cash", 261.59m, 300, 38.41m, null, null));

    [Fact] // US-06-13-AC2, TS-06-075: only cash gives change
    public void Card_is_taken_first_and_cash_pays_the_rest()
        => PaymentRules.Settle(261.59m, [Cash(200), Card(100, last4: "4242")]).Value!.Should().Equal(
            new SettledPayment("Cash", 161.59m, 200, 38.41m, null, null), new SettledPayment("Card", 100, null, null, "A1B2C3D4", "4242"));

    [Fact] // US-06-13 edge cases
    public void Exact_cash_gives_no_change_and_a_free_sale_has_no_payment()
    {
        PaymentRules.Settle(10, [Cash(10)]).Value![0].ChangeAmount.Should().Be(0);
        PaymentRules.Settle(0, []).Value.Should().BeEmpty();
    }

    [Fact] // US-06-13-AC3, AC4, TS-06-076, TS-06-077
    public void Payments_must_cover_the_total_and_cards_may_not_exceed_it()
    {
        Refusal(261.59m, Card(100), Cash(150)).Should().Be("SALES.PAYMENT_INSUFFICIENT");
        Refusal(261.59m, Cash(261.58m)).Should().Be("SALES.PAYMENT_INSUFFICIENT");
        Refusal(261.59m).Should().Be("SALES.PAYMENT_INSUFFICIENT");
        Refusal(261.59m, Card(300)).Should().Be("SALES.PAYMENT_EXCEEDS_TOTAL");
        Refusal(261.59m, Card(200), Card(61.60m)).Should().Be("SALES.PAYMENT_EXCEEDS_TOTAL");
        Refusal(0, Card(1)).Should().Be("SALES.PAYMENT_EXCEEDS_TOTAL");
        PaymentRules.Settle(50, [Card(50), Cash(20)]).Error!.FieldErrors.Should().ContainKey("payments[1].tenderedAmount", "nothing is left to pay in cash");
        PaymentRules.Settle(0, [Cash(20)]).Error!.Kind.Should().Be(ErrorKind.Validation);
    }

    [Fact] // US-06-13-AC6, TS-06-079
    public void One_cash_and_three_card_payments_at_most()
    {
        PaymentRules.Check([Cash(1), Card(1), Card(1), Card(1)]).Should().BeNull();
        FieldError("payments", Cash(1), Cash(1)).Should().Be("SALES.TOO_MANY_PAYMENTS");
        FieldError("payments", Card(1), Card(1), Card(1), Card(1)).Should().Be("SALES.TOO_MANY_PAYMENTS");
    }

    [Fact] // VR-06-016, VR-06-019, VR-06-020
    public void Malformed_payments_are_refused()
    {
        FieldError("payments[0].method", [null]).Should().Be("COMMON.VALUE_INVALID");
        FieldError("payments[0].method", new Payment("Cheque", 1, 1, null, null)).Should().Be("COMMON.VALUE_INVALID");
        FieldError("payments[0].tenderedAmount", Cash(null)).Should().Be("SALES.AMOUNT_INVALID");
        FieldError("payments[0].tenderedAmount", Cash(0)).Should().Be("SALES.AMOUNT_INVALID");
        FieldError("payments[0].tenderedAmount", Cash(1_000_000.01m)).Should().Be("SALES.AMOUNT_INVALID");
        FieldError("payments[0].amount", Card(1.005m)).Should().Be("SALES.AMOUNT_INVALID");
        FieldError("payments[0].terminalReference", Card(1, "A1-")).Should().Be("SALES.CARD_REFERENCE_INVALID");
        FieldError("payments[0].cardLast4", Card(1, last4: "42a2")).Should().Be("SALES.CARD_LAST4_INVALID");
        PaymentRules.Check([Card(1, " ")])!.Code.Should().Be("SALES.CARD_REFERENCE_REQUIRED");
    }
}
