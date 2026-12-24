using FluentAssertions;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Inventory.Tests;

public class BatchFormatTests
{
    [Theory] // US-04-03-AC1, BR-04-004, US-04-01 edge case
    [InlineData(" b100 ", "B100", true)]
    [InlineData("a-1/2.c", "A-1/2.C", true)]
    [InlineData("ب١٢٣", "ب123", true)]
    [InlineData("", "", false)]
    [InlineData("A B", "A B", false)]
    [InlineData("=HYPERLINK(1)", "=HYPERLINK(1)", false)]
    [InlineData("12345678901234567890123456789012345678901", "12345678901234567890123456789012345678901", false)]
    public void Batch_numbers_are_normalized_and_checked(string text, string normalized, bool valid)
    {
        BatchFormat.NormalizeNumber(text).Should().Be(normalized);
        BatchFormat.IsValidNumber(normalized).Should().Be(valid);
    }

    [Theory] // US-04-03-AC5, TS-04-018
    [InlineData("2027-03-31", "2027-03-31")]
    [InlineData("03/2027", "2027-03-31")]
    [InlineData("2/2028", "2028-02-29")]
    [InlineData("٠٣/٢٠٢٧", "2027-03-31")]
    [InlineData("13/2027", null)]
    [InlineData("2027-02-30", null)]
    [InlineData("31/03/2027", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void An_expiry_is_a_date_or_the_last_day_of_a_month(string? text, string? expected)
        => BatchFormat.ParseExpiry(text)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture).Should().Be(expected);
}
