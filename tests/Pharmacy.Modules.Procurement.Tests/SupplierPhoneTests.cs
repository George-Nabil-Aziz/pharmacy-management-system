using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

public sealed class SupplierPhoneTests
{
    [Theory] // VR-05-005, US-05-03 edge case
    [InlineData("01012345678", "+201012345678")]
    [InlineData("+20 101 234-5678", "+201012345678")]
    [InlineData("٠١٥١٢٣٤٥٦٧٨", "+201512345678")]
    [InlineData("02 2345 6789", "+20223456789")]
    [InlineData("034567890", "+2034567890")]
    [InlineData("12345", null)]
    [InlineData("0101234", null)]
    [InlineData("010123456", null)] // a mobile with missing digits
    [InlineData("01312345678", null)]
    [InlineData("+441234567890", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalizes_egyptian_mobile_and_landline_numbers(string? input, string? expected)
        => SupplierPhone.Normalize(input).Should().Be(expected);
}
