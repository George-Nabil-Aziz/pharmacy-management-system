using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class BatchStockTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);

    private static BatchFacts Facts(DateOnly expiry, bool quarantined = false)
        => new(Guid.NewGuid(), Guid.NewGuid(), "B1", expiry, 12.5m, null, quarantined, DateTimeOffset.UnixEpoch);

    private static BatchStock Stock(int onHand, int reserved = 0, long sequence = 4) => new(Facts(Today.AddDays(100)), onHand, reserved, sequence);

    [Theory] // US-04-01-AC3, TS-04-003, BR-04-002
    [InlineData(true, 0, 0, "Quarantined")]
    [InlineData(true, 0, 5, "Quarantined")]
    [InlineData(true, 1, 0, "Quarantined")]
    [InlineData(true, 1, 5, "Quarantined")]
    [InlineData(false, 0, 0, "Expired")]
    [InlineData(false, 0, 5, "Expired")]
    [InlineData(false, 1, 0, "Depleted")]
    [InlineData(false, 1, 5, "Active")]
    public void The_status_is_derived_in_the_order_quarantined_expired_depleted_active(bool quarantined, int daysToExpiry, int onHand, string status)
        => BatchStatus.Derive(quarantined, Today.AddDays(daysToExpiry), onHand, Today).Should().Be(status);

    [Theory] // US-09-08-AC1, TS-09-053, BR-04-001: the last day of the window is excluded
    [InlineData(false, 0, "Expired")]
    [InlineData(false, 1, "DoNotSellWindow")]
    [InlineData(false, 30, "DoNotSellWindow")]
    [InlineData(false, 31, null)]
    [InlineData(true, 31, "Quarantined")]
    [InlineData(true, 0, "Quarantined")]
    public void A_batch_may_be_sold_after_the_do_not_sell_window_only(bool quarantined, int daysToExpiry, string? reason)
        => Facts(Today.AddDays(daysToExpiry), quarantined).IneligibleReason(Today, Today.AddDays(30)).Should().Be(reason);

    [Fact] // US-04-02-AC1 and its edge case
    public void Movements_chain_the_balance_and_the_sequence()
    {
        var stock = Stock(10);

        stock.Apply(MovementType.Sale, 3).Value.Should().Be(new LedgerEntry(-3, 7, 5));
        stock.Apply(MovementType.SalesReturn, 1).Value.Should().Be(new LedgerEntry(1, 8, 6));
        (stock.OnHand, stock.LastSequence, stock.ReadSequence).Should().Be((8, 6L, 4L));
    }

    [Theory] // US-04-02-AC2, AC3
    [InlineData(2, 0, 3, "INVENTORY.INSUFFICIENT_STOCK")]
    [InlineData(10, 8, 3, "INVENTORY.RESERVATION_CONFLICT")]
    public void More_than_the_available_quantity_is_refused_and_changes_nothing(int onHand, int reserved, int quantity, string code)
    {
        var stock = Stock(onHand, reserved);

        stock.Apply(MovementType.AdjustmentDecrease, quantity).Error!.Code.Should().Be(code);
        (stock.OnHand, stock.LastSequence).Should().Be((onHand, 4L));
        stock.Apply(MovementType.AdjustmentDecrease, onHand - reserved).IsSuccess.Should().BeTrue("everything available may go");
    }

    [Fact] // VR-04-001: an opening balance may have 5,000 lines of a million units of one batch
    public void More_than_a_balance_can_hold_is_refused_and_changes_nothing()
    {
        var stock = Stock(int.MaxValue - 1);

        stock.Apply(MovementType.OpeningBalance, 2).Error!.Code.Should().Be("INVENTORY.INVALID_QUANTITY");
        (stock.OnHand, stock.LastSequence).Should().Be((int.MaxValue - 1, 4L));
        stock.Apply(MovementType.OpeningBalance, 1).IsSuccess.Should().BeTrue();
    }

    [Fact] // US-04-02-AC5, TS-04-011: SPEC-04 §6.3
    public void Every_movement_type_has_the_sign_and_document_of_the_matrix()
    {
        MovementType.All.Select(t => (t.Code, t.Sign, t.SourceDocumentType)).Should().Equal(
            ("Receipt", 1, "GoodsReceipt"), ("ReceiptReversal", -1, "GoodsReceipt"), ("Sale", -1, "Sale"), ("SaleVoid", 1, "Sale"), ("SalesReturn", 1, "SalesReturn"),
            ("AdjustmentIncrease", 1, "StockAdjustment"), ("AdjustmentDecrease", -1, "StockAdjustment"), ("WriteOffDamaged", -1, "WriteOff"), ("WriteOffExpired", -1, "WriteOff"),
            ("OpeningBalance", 1, "OpeningBalance"), ("SupplierReturn", -1, "SupplierReturn"),
            ("StocktakeVariance", 1, "Stocktake"), ("StocktakeVariance", -1, "Stocktake"));
        foreach (var quantity in new[] { 0, -1 })
        {
            FluentActions.Invoking(() => Stock(10).Apply(MovementType.Sale, quantity)).Should().Throw<ArgumentOutOfRangeException>();
        }
    }
}
