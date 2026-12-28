using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Tests;

public sealed class ReturnRulesTests
{
    private static readonly PaidWith[] CardAndCash = [new("Card", 100, "4242"), new("Cash", 161.59m)];

    private static Dictionary<string, decimal> Refunded(decimal cash = 0, decimal card = 0) => new() { ["Cash"] = cash, ["Card"] = card };

    [Fact] // US-06-21-AC2, TS-06-123, BR-06-021: 147.93 for 20 units, half and half
    public void The_last_return_gets_the_rest()
    {
        var line = new SoldLine(20, 147.93m, 0, 0, 0, 0);

        ReturnRules.Refund(line, 10).Amount.Should().Be(73.97m);
        ReturnRules.Refund(line with { ReturnedQuantity = 10, ReturnedAmount = 73.97m }, 10).Amount.Should().Be(73.96m);
        ReturnRules.Refund(line, 20).Amount.Should().Be(147.93m);
    }

    [Fact] // CS-05, FR-06-048: holds for every line and every way to bring it back, also when each share is rounded up
    public void Partial_refunds_add_up_to_what_was_paid_and_never_exceed_it()
    {
        var random = new Random(2106);
        for (var run = 0; run < 3_000; run++)
        {
            var total = random.Next(0, run % 2 == 0 ? 30 : 100_000) / 100m;
            var line = new SoldLine(random.Next(1, 60), total, decimal.Round(total * random.Next(0, 50) / 100, 2), 0, 0, 0);
            while (line.ReturnedQuantity < line.Quantity)
            {
                var quantity = random.Next(1, line.Quantity - line.ReturnedQuantity + 1);
                var refund = ReturnRules.Refund(line, quantity);
                Assert.True(refund is { Amount: >= 0, Tax: >= 0 }, $"run {run}");
                line = line with { ReturnedQuantity = line.ReturnedQuantity + quantity, ReturnedAmount = line.ReturnedAmount + refund.Amount, ReturnedTax = line.ReturnedTax + refund.Tax };
                Assert.True(line.ReturnedAmount <= line.Total && line.ReturnedTax <= line.Tax, $"run {run}");
            }

            Assert.Equal((line.Total, line.Tax), (line.ReturnedAmount, line.ReturnedTax));
        }
    }

    [Fact] // BR-06-021: rounding up a small amount again and again must not leave more tax than money for the last return
    public void A_cheap_line_can_come_back_unit_by_unit()
        => ReturnAll(2.12m, 0.26m, 18, 1);

    [Fact] // BR-06-021, FR-06-048
    public void No_way_to_return_a_line_refunds_more_tax_than_money()
    {
        foreach (var rate in new[] { 0m, 5m, 14m, 100m })
        {
            for (var cents = 1; cents <= 400; cents++)
            {
                var total = cents / 100m;
                var tax = decimal.Round(total * rate / (100 + rate), 2, MidpointRounding.AwayFromZero);
                foreach (var quantity in new[] { 1, 2, 3, 7, 18, 30, 100 })
                {
                    foreach (var size in new[] { 1, 2, 5, 11 })
                    {
                        ReturnAll(total, tax, quantity, size);
                    }
                }
            }
        }
    }

    /// <summary>Returns a line in parts of one size, each from up to three batches, and checks every refund and their sum.</summary>
    private static void ReturnAll(decimal total, decimal tax, int quantity, int size)
    {
        var line = new SoldLine(quantity, total, tax, 0, 0, 0);
        while (line.ReturnedQuantity < quantity)
        {
            var part = Math.Min(size, quantity - line.ReturnedQuantity);
            var refund = ReturnRules.Refund(line, part);
            var batches = ReturnRules.Split(refund, part < 3 ? [part] : [1, part - 2, 1]);
            if (refund.Tax < 0 || refund.Tax > refund.Amount || batches.Any(b => b.Tax < 0 || b.Tax > b.Amount) || batches.Sum(b => b.Amount) != refund.Amount || batches.Sum(b => b.Tax) != refund.Tax)
            {
                Assert.Fail($"{total} with tax {tax}, {quantity} units by {size}, after {line.ReturnedQuantity}: {refund}");
            }

            line = line with { ReturnedQuantity = line.ReturnedQuantity + part, ReturnedAmount = line.ReturnedAmount + refund.Amount, ReturnedTax = line.ReturnedTax + refund.Tax };
        }

        Assert.Equal((total, tax), (line.ReturnedAmount, line.ReturnedTax));
    }

    [Fact] // US-06-21-AC2: the batches of a return share its refund
    public void The_parts_of_a_refund_add_up_and_are_never_negative()
    {
        ReturnRules.Split(new RefundShare(73.97m, 0), [8, 2]).Should().Equal(new RefundShare(59.18m, 0), new RefundShare(14.79m, 0));
        var random = new Random(2121);
        for (var run = 0; run < 3_000; run++)
        {
            var amount = random.Next(0, run % 2 == 0 ? 20 : 100_000) / 100m;
            var refund = new RefundShare(amount, decimal.Round(amount * random.Next(0, 50) / 100, 2));

            var parts = ReturnRules.Split(refund, [.. Enumerable.Range(0, random.Next(1, 8)).Select(_ => random.Next(1, 30))]);

            Assert.True(parts.All(p => p.Tax >= 0 && p.Amount >= p.Tax), $"run {run}");
            Assert.Equal(refund, new RefundShare(parts.Sum(p => p.Amount), parts.Sum(p => p.Tax)));
        }
    }

    [Fact] // BR-06-022, US-06-22-AC6, US-06-22-AC8
    public void Large_late_and_controlled_returns_need_an_approval()
    {
        ReturnRules.ApprovalReasons(1000, 0, 1000, false, false).Should().BeEmpty();
        ReturnRules.ApprovalReasons(400, 600, 1000, false, false).Should().BeEmpty();
        ReturnRules.ApprovalReasons(400, 600.01m, 1000, false, false).Should().Equal("AmountAboveThreshold");
        ReturnRules.ApprovalReasons(1000.01m, 0, 1000, true, true).Should().Equal("AmountAboveThreshold", "OutsideWindow", "ControlledMedicine");
    }

    [Fact] // US-06-22-AC1, US-06-23-AC4: the documented texts of the approvals
    public void An_approval_names_the_return_and_the_refunds()
    {
        var (sale, a, b) = (Guid.Parse("0193a1c2-0000-7000-8000-00000000000b"), Guid.Parse("0193a1c2-0000-7000-8000-00000000000c"), Guid.Parse("0193a1c2-0000-7000-8000-00000000000d"));

        SaleOverrideContext.ReturnText(sale, 73.9m, 900, [(b, 2), (a, 8)]).Should().Be($"ReturnApproval|{sale}|73.90|900.00|{a}:8,{b}:2");
        SaleOverrideContext.RefundText(sale, [new("Cash", 60), new("Card", 5, "REF1"), new("Card", 5.5m, "REF2")]).Should().Be($"RefundMethod|{sale}|Card:10.50,Cash:60.00");
    }

    [Fact] // SPEC-06 §13 case 11, US-06-21-AC2: B2 8 and B1 2
    public void The_latest_expiry_comes_back_first()
    {
        var (b1, b2) = (new ReturnableBatch(Guid.NewGuid(), new(2027, 1, 31), 12), new ReturnableBatch(Guid.NewGuid(), new(2027, 4, 30), 8));

        ReturnRules.TakeLatestExpiryFirst([b1, b2], 10).Should().Equal((b2.AllocationId, 8), (b1.AllocationId, 2));
        ReturnRules.TakeLatestExpiryFirst([b1, b2], 21).Should().BeNull();
    }

    [Fact] // US-06-23-AC1, TS-06-137
    public void Refunds_go_to_cash_first_and_then_to_the_cards()
    {
        ReturnRules.Suggest(200, CardAndCash, Refunded()).Should().Equal(new SuggestedRefund("Cash", 161.59m, null), new SuggestedRefund("Card", 38.41m, "4242"));
        ReturnRules.Suggest(50, CardAndCash, Refunded(cash: 141.59m)).Should().Equal(new SuggestedRefund("Cash", 20, null), new SuggestedRefund("Card", 30, "4242"));
        ReturnRules.Suggest(30, [new("Card", 10, "1111"), new("Card", 40, "2222")], Refunded(card: 15)).Should().Equal(new SuggestedRefund("Card", 30, "2222"));
        ReturnRules.Suggest(0, CardAndCash, Refunded()).Should().BeEmpty();
    }

    [Fact] // FR-06-050: a terminal gives back at most what the card paid
    public void Each_card_keeps_what_earlier_refunds_left_of_it()
    {
        PaidWith[] payments = [new("Card", 10, "1111"), new("Cash", 5), new("Card", 40)];

        ReturnRules.CardsLeft(payments, Refunded()).Should().Equal(new RefundableCard(10, "1111"), new RefundableCard(40, null));
        ReturnRules.CardsLeft(payments, Refunded(cash: 5, card: 15)).Should().Equal(new RefundableCard(0, "1111"), new RefundableCard(35, null));
        ReturnRules.CardsLeft([new("Cash", 5)], Refunded()).Should().BeEmpty();
    }

    [Fact] // US-06-23-AC4
    public void More_than_was_paid_with_a_method_is_another_method()
    {
        bool Other(decimal cashBefore, params Refund[] refunds) => ReturnRules.IsOtherMethod(refunds, CardAndCash, Refunded(cash: cashBefore));

        Other(0, new Refund("Cash", 161.59m), new Refund("Card", 100)).Should().BeFalse();
        Other(0, new Refund("Cash", 161.60m)).Should().BeTrue();
        Other(100, new Refund("Cash", 61.60m)).Should().BeTrue("earlier refunds count");
        Other(0, new Refund("Card", 60), new Refund("Card", 40.01m)).Should().BeTrue();
    }

    [Fact] // VR-06-034, US-06-23-AC3
    public void Refunds_must_be_complete_and_equal_to_the_total()
    {
        string? Field(string field, decimal total, params Refund?[] refunds) => ReturnRules.Check(refunds, total) is { Kind: ErrorKind.Validation } e ? e.FieldErrors!.GetValueOrDefault(field)?[0] : null;

        ReturnRules.Check([new("Cash", 5), new("Card", 5, "REF123")], 10).Should().BeNull();
        ReturnRules.Check([], 0).Should().BeNull();
        ReturnRules.Check([new("Card", 5)], 5)!.Code.Should().Be("SALES.CARD_REFERENCE_REQUIRED");
        Field("refunds", 10, new Refund("Cash", 9.99m)).Should().Be("SALES.REFUND_TOTAL_INVALID");
        Field("refunds", 10, new Refund("Cash", 5), new Refund("Cash", 5)).Should().Be("SALES.TOO_MANY_PAYMENTS");
        Field("refunds[0].method", 10, [null]).Should().Be("COMMON.VALUE_INVALID");
        Field("refunds[0].amount", 10, new Refund("Cash", 0)).Should().Be("SALES.AMOUNT_INVALID");
        Field("refunds[0].terminalReference", 10, new Refund("Card", 10, "x")).Should().Be("SALES.CARD_REFERENCE_INVALID");
    }
}
