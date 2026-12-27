using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class ApprovalTests
{
    [Fact] // BR-04-013, BR-G-18
    public void The_value_is_rounded_once()
        => Approval.ValueOf([(4, 12.5m), (3, 0.335m), (1, 0.01m)]).Should().Be(51.02m, "50 + 1.005 + 0.01 = 51.015");

    [Theory] // US-04-11-AC1, AC2, AC3, E-17
    [InlineData(1000.00, false, false)]
    [InlineData(1000.01, false, true)]
    [InlineData(10, true, true)]
    public void Approval_is_needed_above_the_threshold_and_for_controlled_medicines(decimal value, bool controlled, bool required)
        => Approval.IsRequired(value, 1000, controlled).Should().Be(required);

    [Theory] // US-04-11-AC9, BR-04-034
    [InlineData(0, 5.0, true)]
    [InlineData(4.9999, 5.0, true)]
    [InlineData(5, 5.0, false)]
    [InlineData(0, null, true)]
    [InlineData(0.0001, null, false)]
    [InlineData(0, 0.0, true)]
    public void A_cost_of_0_or_below_the_last_one_is_doubtful(decimal cost, double? last, bool doubtful)
        => Approval.IsDoubtfulCost(cost, (decimal?)last).Should().Be(doubtful);
}
