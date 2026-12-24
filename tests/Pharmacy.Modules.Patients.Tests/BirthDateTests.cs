using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class BirthDateTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);

    [Fact] // US-07-01-AC2, TS-07-003
    public void Approximate_age_becomes_the_year_of_birth()
    {
        BirthDate.TryCreate(null, null, 60, Today, out var birth).Should().BeTrue();
        (birth!.Year, birth.Date, birth.Precision).Should().Be((1966, null, "YearOnly"));
        birth.AgeOn(Today).Should().Be(60);
    }

    [Fact] // US-07-01 edge case: newborn
    public void Age_zero_is_accepted()
    {
        BirthDate.TryCreate(null, null, 0, Today, out var birth).Should().BeTrue();
        birth!.Year.Should().Be(2026);
    }

    [Theory]
    [InlineData("1990-11-09", 36)]
    [InlineData("1990-11-10", 35)]
    [InlineData("2026-11-09", 0)]
    [InlineData("1996-02-29", 30)]
    public void Exact_age(string date, int age)
    {
        BirthDate.TryCreate(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), null, null, Today, out var birth).Should().BeTrue();
        birth!.Precision.Should().Be("Exact");
        birth.AgeOn(Today).Should().Be(age);
    }

    [Fact]
    public void Nothing_given_is_valid()
    {
        BirthDate.TryCreate(null, null, null, Today, out var birth).Should().BeTrue();
        birth.Should().BeNull();
    }

    [Theory] // VR-07-005
    [InlineData("2026-11-10", null, null)]
    [InlineData("1895-11-08", null, null)]
    [InlineData(null, 2027, null)]
    [InlineData(null, 1895, null)]
    [InlineData(null, null, -1)]
    [InlineData(null, null, 131)]
    [InlineData(null, null, int.MinValue)]
    [InlineData(null, int.MinValue, null)]
    [InlineData("1990-01-01", 1990, null)]
    [InlineData(null, 1990, 36)]
    public void Invalid_values(string? date, int? year, int? age)
        => BirthDate.TryCreate(date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), year, age, Today, out _).Should().BeFalse();
}
