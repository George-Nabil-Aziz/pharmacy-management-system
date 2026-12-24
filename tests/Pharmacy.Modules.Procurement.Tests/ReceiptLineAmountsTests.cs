using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

/// <summary>FR-05-010, A-16: the cost of a receipt line, with the bonus spread over everything received.</summary>
public sealed class ReceiptLineAmountsTests
{
    [Theory] // US-05-04-AC2, US-05-06-AC1 and the worked examples of SPEC-05 §13; amounts by hand
    [InlineData(10, 1, 102.00, 5, 20, 1020.00, 51.00, 969.00, 220, 4.4045)]     // 969 / 220 = 4.40454…
    [InlineData(10, 1, 102.00, 0, 20, 1020.00, 0.00, 1020.00, 220, 4.6364)]     // 1020 / 220 = 4.63636…
    [InlineData(5, 0, 50.00, 0, 10, 250.00, 0.00, 250.00, 50, 5.0000)]
    [InlineData(10, 1, 12.3333, 0, 3, 123.33, 0.00, 123.33, 33, 3.7373)]        // E-13: 123.333 -> 123.33; 3.73727…
    [InlineData(0, 5, 0.00, 0, 24, 0.00, 0.00, 0.00, 120, 0.0000)]              // E-01: only bonus
    [InlineData(3, 0, 10.00, 100, 1, 30.00, 30.00, 0.00, 3, 0.0000)]
    [InlineData(1, 0, 0.125, 0, 1, 0.13, 0.00, 0.13, 1, 0.1300)]                // half away from zero
    [InlineData(1, 0, 0.50, 25, 1, 0.50, 0.13, 0.37, 1, 0.3700)]                // discount 0.125 -> 0.13
    [InlineData(1, 0, 1.00, 0, 20_000, 1.00, 0.00, 1.00, 20_000, 0.0001)]       // 0.00005 -> 0.0001
    public void Worked_examples(int paid, int bonus, decimal packCost, decimal discountPercent, int packSize, decimal gross, decimal discount, decimal net, int units, decimal unitCost)
        => ReceiptLineAmounts.Calculate(paid, bonus, packCost, discountPercent, packSize).Should().Be(new ReceiptLineAmounts(gross, discount, net, units, unitCost));

    [Fact] // TS-05-017, SPEC-05 E-13: what the unit cost loses by rounding stays below half of its last digit per unit
    public void Random_lines_keep_the_rounding_rules()
    {
        var random = new Random(20261224);
        for (var i = 0; i < 20_000; i++)
        {
            var (paid, bonus, packSize) = (random.Next(1, 500), random.Next(0, 100), random.Next(1, 200));
            var (packCost, percent) = (random.Next(1, 10_000_000) / 10_000m, random.Next(0, 10_001) / 100m);

            var line = ReceiptLineAmounts.Calculate(paid, bonus, packCost, percent, packSize);

            line.BaseUnits.Should().Be((paid + bonus) * packSize);
            line.Net.Should().Be(line.Gross - line.Discount).And.BeInRange(0, line.Gross);
            Math.Abs(line.Gross - paid * packCost).Should().BeLessThanOrEqualTo(0.005m);
            Math.Abs(line.Discount - line.Gross * percent / 100).Should().BeLessThanOrEqualTo(0.005m);
            decimal.Round(line.UnitCost, 4).Should().Be(line.UnitCost);
            Math.Abs(line.Net - line.BaseUnits * line.UnitCost).Should().BeLessThanOrEqualTo(0.00005m * line.BaseUnits);
        }
    }
}
