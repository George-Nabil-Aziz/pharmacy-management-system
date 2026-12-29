using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class NationalIdTests
{
    [Theory] // US-07-13-AC5, TS-07-088, VR-07-008
    [InlineData("29001011234567", "29001011234567")]
    [InlineData("٢٩٠٠١٠١١٢٣٤٥٦٧", "29001011234567")]
    [InlineData(" 290 0101-1234567 ", "29001011234567")]
    [InlineData("2900101123", null)]
    [InlineData("290010112345678", null)]
    [InlineData("2900101123456X", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void It_has_14_digits(string? input, string? expected) => NationalId.Normalize(input).Should().Be(expected);

    [Fact] // US-07-13-AC3
    public void Only_the_last_four_digits_are_shown() => NationalId.Mask("4567").Should().Be("••••••••••4567");
}
