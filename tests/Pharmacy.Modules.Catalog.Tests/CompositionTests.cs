using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Tests;

public class CompositionTests
{
    [Fact] // US-03-05-AC1 and edge case, TS-03-033: no trailing zeros
    public void Strength_text_joins_the_ingredients_in_order()
    {
        Composition.StrengthText([new Strength(500.0000m, "mg"), new Strength(2.5000m, "mg/5mL")]).Should().Be("500 mg / 2.5 mg/5mL");
        Composition.StrengthText([]).Should().BeNull();
    }

    [Fact]
    public void Strength_text_never_exceeds_the_column()
        => Composition.StrengthText([.. Enumerable.Repeat(new Strength(123456.7891m, "mcg/dose"), 10)])!.Length.Should().BeLessThanOrEqualTo(100);

    [Theory] // US-03-05-AC2, TS-03-033
    [InlineData(null, "250 mg")]
    [InlineData("500 mg", "250 mg")] // written by the system for the old composition, so it must not stay behind
    [InlineData("500 (extra)", "500 (extra)")]
    public void Only_a_text_typed_by_a_user_survives_a_new_composition(string? current, string expected)
        => Composition.StrengthTextAfterChange(current, [new Strength(500, "mg")], [new Strength(250, "mg")]).Should().Be(expected);

    [Theory] // US-03-05-AC4, VR-03-011, TS-03-035
    [InlineData("0", "mg", false, true)]
    [InlineData("0.0001", "mg", true, true)]
    [InlineData("0.00001", "mg", false, true)]
    [InlineData("999999.9999", "%", true, true)]
    [InlineData("1000000", "IU", false, true)]
    [InlineData("1", "grams", true, false)]
    public void Strength_value_and_unit_are_checked(string value, string unit, bool validValue, bool validUnit)
    {
        Composition.IsValidStrength(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(validValue);
        Composition.StrengthUnits.Contains(unit).Should().Be(validUnit);
    }
}
