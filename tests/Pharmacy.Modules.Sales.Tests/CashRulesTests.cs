using FluentAssertions;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Tests;

public sealed class CashRulesTests
{
    [Theory] // US-06-08-AC5, TS-06-045
    [InlineData("0", true)]
    [InlineData("100000.00", true)]
    [InlineData("10.500", true)]
    [InlineData("-1.00", false)]
    [InlineData("100000.01", false)]
    [InlineData("10.005", false)]
    public void The_opening_float_is_an_amount_within_the_limits(string value, bool valid)
        => CashRules.IsOpeningFloat(Number(value)).Should().Be(valid);

    [Theory] // VR-06-026
    [InlineData("0.01", true)]
    [InlineData("100000", true)]
    [InlineData("0", false)]
    [InlineData("-5", false)]
    [InlineData("100000.01", false)]
    public void Cash_in_and_out_need_a_positive_amount(string value, bool valid)
        => CashRules.IsMovementAmount(Number(value)).Should().Be(valid);

    [Fact]
    public void A_missing_amount_is_not_valid()
    {
        CashRules.IsOpeningFloat(null).Should().BeFalse();
        CashRules.IsMovementAmount(null).Should().BeFalse();
        CashRules.IsCount(null, null).Should().BeFalse();
    }

    [Theory] // US-06-10-AC4, TS-06-055
    [InlineData("1824.03", false)]
    [InlineData("1824.00", true)]
    public void The_denominations_must_add_up_to_the_counted_cash(string counted, bool valid)
        => CashRules.IsCount(Number(counted), [new(200, 9), new(10, 2), new(1, 4), new(0.25m, 0)]).Should().Be(valid);

    [Fact] // FR-06-023, VR-06-024
    public void Only_real_denominations_with_a_count_of_zero_or_more_are_accepted()
    {
        CashRules.IsCount(3, [new(3, 1)]).Should().BeFalse("there is no 3 EGP note");
        CashRules.IsCount(90, [new(100, 1), new(10, -1)]).Should().BeFalse();
        CashRules.IsCount(20, [new(10, 1), new(10, 1)]).Should().BeFalse("each denomination is counted once");
        CashRules.IsCount(387.75m, [.. new[] { 200m, 100, 50, 20, 10, 5, 1, 0.50m, 0.25m }.Select(d => new DenominationCount(d, 1))]).Should().BeFalse();
        CashRules.IsCount(386.75m, [.. new[] { 200m, 100, 50, 20, 10, 5, 1, 0.50m, 0.25m }.Select(d => new DenominationCount(d, 1))]).Should().BeTrue();
    }

    [Theory] // VR-06-024
    [InlineData("0", true)]
    [InlineData("10000000", true)]
    [InlineData("10000000.01", false)]
    [InlineData("-0.01", false)]
    [InlineData("1.001", false)]
    public void The_denominations_are_optional(string counted, bool valid)
        => CashRules.IsCount(Number(counted), null).Should().Be(valid);

    [Fact] // BR-06-028, US-06-10-AC1, TS-06-052
    public void Expected_cash_is_the_sum_of_the_signed_movements()
    {
        var expected = CashMovementType.OpeningFloat.LedgerAmount(500m) + CashMovementType.SaleCash.LedgerAmount(1861.59m) + CashMovementType.SaleVoid.LedgerAmount(61.59m)
            + CashMovementType.RefundCash.LedgerAmount(73.97m) + CashMovementType.CashIn.LedgerAmount(200m) + CashMovementType.CashOut.LedgerAmount(600m);

        expected.Should().Be(1826.03m);
        (expected + CashMovementType.ExpensePayout.LedgerAmount(125m) + CashMovementType.ExpensePayoutReversal.LedgerAmount(25m)).Should().Be(1726.03m); // US-09-15
    }

    [Theory] // FR-06-024: only above the tolerance, in both directions
    [InlineData("-5.00", false)]
    [InlineData("5.00", false)]
    [InlineData("-5.01", true)]
    [InlineData("5.01", true)]
    public void A_variance_above_the_tolerance_must_be_explained(string variance, bool above)
        => CashRules.IsAboveTolerance(Number(variance), 5.00m).Should().Be(above);

    private static decimal Number(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
