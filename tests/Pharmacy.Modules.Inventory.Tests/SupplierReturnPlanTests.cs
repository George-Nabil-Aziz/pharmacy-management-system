using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class SupplierReturnPlanTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);
    private static readonly Guid Medicine = Guid.NewGuid();

    private static BatchStock Batch(int daysToExpiry, int onHand, int reserved = 0, bool quarantined = false)
        => new(new BatchFacts(Guid.NewGuid(), Medicine, "B", Today.AddDays(daysToExpiry), 1, null, quarantined, DateTimeOffset.UnixEpoch), onHand, reserved, 1);

    private static SupplierReturnLine Line(int quantity, BatchStock? batch = null) => new(Medicine, quantity, batch?.Facts.Id);

    private static IEnumerable<(BatchStock, int, bool)> Picks(SupplierReturnPlan plan) => plan.Picks.Select(p => (p.Batch, p.Quantity, p.IsManual));

    [Fact] // US-05-16-AC1, US-04-04-AC9, BR-04-010
    public void Everything_available_goes_back_first_expired_first_out()
    {
        var (expired, quarantined, reserved, later) = (Batch(-5, 4), Batch(10, 6, quarantined: true), Batch(20, 5, reserved: 1), Batch(90, 10));

        Picks(SupplierReturnPlan.Make([Line(8), Line(7)], [later, reserved, quarantined, expired])).Should().Equal((expired, 4, false), (quarantined, 6, false), (reserved, 4, false), (later, 1, false));
    }

    [Fact] // BR-05-018: only a choice that differs from the rule needs the permission
    public void Naming_the_batches_that_the_rule_takes_is_no_override()
    {
        var (first, second, third) = (Batch(5, 5), Batch(10, 5), Batch(15, 5));
        BatchStock[] all = [first, second, third];

        Picks(SupplierReturnPlan.Make([Line(2, second), Line(5, first)], all)).Should().Equal([(first, 5, false), (second, 2, false)], "the order of the lines does not matter");
        Picks(SupplierReturnPlan.Make([Line(3), Line(2, second)], all)).Should().Equal((first, 3, false), (second, 2, true));
        Picks(SupplierReturnPlan.Make([Line(6), Line(2, second)], all)).Should().Equal([(first, 5, false), (second, 3, false)], "together that is the rule again");
        Picks(SupplierReturnPlan.Make([Line(1, first), Line(4, third)], all)).Should().Equal((first, 1, true), (third, 4, true));
    }

    [Fact] // US-05-16-AC2
    public void A_shortage_names_the_line_and_what_is_left_for_it()
    {
        var (first, second) = (Batch(5, 5, reserved: 2), Batch(10, 5));

        var plan = SupplierReturnPlan.Make([Line(6), Line(4, first), Line(3, second)], [first, second]);

        plan.Picks.Should().BeEmpty();
        plan.Shortages.Should().Equal(new FefoShortage("0", Medicine, 6, 5), new FefoShortage("1", Medicine, 4, 3));
    }

    [Fact] // INV-05
    public void Held_stock_cannot_leave_and_no_more_is_held_than_there_is()
    {
        var batch = Batch(5, 10, reserved: 3);

        batch.Reserve(4);

        (batch.Reserved, batch.Available, batch.ReadReserved).Should().Be((7, 3, 3));
        batch.Apply(MovementType.Sale, 4).Error!.Code.Should().Be("INVENTORY.RESERVATION_CONFLICT");
        FluentActions.Invoking(() => batch.Reserve(4)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => batch.Release(8)).Should().Throw<ArgumentOutOfRangeException>();
        batch.Release(7);
        batch.Apply(MovementType.SupplierReturn, 10).Value!.BalanceAfter.Should().Be(0);
    }
}
