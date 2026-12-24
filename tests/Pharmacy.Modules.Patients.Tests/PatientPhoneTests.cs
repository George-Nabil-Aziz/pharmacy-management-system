using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class PatientPhoneTests
{
    [Theory] // US-07-01-AC1, AC3, TS-07-001
    [InlineData("01012345678")]
    [InlineData("201012345678")]
    [InlineData("+201012345678")]
    [InlineData("00201012345678")]
    [InlineData("٠١٠١٢٣٤٥٦٧٨")]
    [InlineData("0101 234-5678")]
    [InlineData(" (+20) 101 234 5678 ")]
    public void Egyptian_mobile_forms_give_the_same_number(string input)
        => PatientPhone.Normalize(input).Should().Be("+201012345678");

    [Theory] // US-07-02 edge case: international numbers need the plus sign
    [InlineData("+44 20 7946 0958", "+442079460958")]
    [InlineData("+966501234567", "+966501234567")]
    [InlineData("0131234567", null)]
    [InlineData("01312345678", null)]
    [InlineData("0101234567", null)]
    [InlineData("010123456789", null)]
    [InlineData("442079460958", null)]
    [InlineData("+20223456789", null)] // Egyptian landline
    [InlineData("+1234567", null)]
    [InlineData("+1234567890123456", null)]
    [InlineData("0101234567a", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Other_numbers(string? input, string? expected)
        => PatientPhone.Normalize(input).Should().Be(expected);

    [Theory] // US-07-02-AC2, AC6
    [InlineData("345678", "345678")]
    [InlineData("٣٤٥ ٦٧٨", "345678")]
    [InlineData("12345", null)]
    [InlineData("1234567890123456", null)]
    [InlineData("34567x", null)]
    public void Suffix_needs_six_digits(string input, string? expected)
        => PatientPhone.Suffix(input).Should().Be(expected);

    [Fact] // US-07-02-AC5
    public void Mask_shows_only_the_last_four_digits()
        => PatientPhone.Mask("+201012345678").Should().Be("•••••••5678");
}
