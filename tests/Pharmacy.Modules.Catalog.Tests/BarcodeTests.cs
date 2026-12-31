using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Tests;

public class BarcodeTests
{
    [Theory] // US-03-06-AC2, TS-03-041: GS1 mod-10 for every GTIN length
    [InlineData("96385074", null)] // GTIN-8
    [InlineData("036000291452", null)] // GTIN-12 (UPC-A)
    [InlineData("5901234123457", null)] // GTIN-13
    [InlineData("4006381333931", null)]
    [InlineData("10614141000415", null)] // GTIN-14
    [InlineData("0000000000000", null)]
    [InlineData("96385075", Barcode.InvalidChecksum)]
    [InlineData("036000291453", Barcode.InvalidChecksum)]
    [InlineData("5901234123458", Barcode.InvalidChecksum)]
    [InlineData("10614141000416", Barcode.InvalidChecksum)]
    [InlineData("59012341234", Barcode.InvalidFormat)] // 11 digits
    [InlineData("590123412345A", Barcode.InvalidFormat)]
    [InlineData("", Barcode.InvalidFormat)]
    public void Gtin_validation(string code, string? error) => Barcode.Validate(code, Barcode.Gtin).Should().Be(error);

    [Theory] // US-03-06-AC3, TS-03-042
    [InlineData("P", null)]
    [InlineData("PH-0012", null)]
    [InlineData("a.b_c-9", null)]
    [InlineData("5901234123458", null)] // a legacy code with a wrong check digit is entered as Internal
    [InlineData("12345678901234567890123456789012", null)]
    [InlineData("123456789012345678901234567890123", Barcode.InvalidFormat)] // 33 characters
    [InlineData("PH 0012", Barcode.InvalidFormat)]
    [InlineData("كود", Barcode.InvalidFormat)]
    [InlineData("", Barcode.InvalidFormat)]
    public void Internal_validation(string code, string? error) => Barcode.Validate(code, Barcode.Internal).Should().Be(error);

    [Theory] // US-03-06-AC4, AC8 and edge cases
    [InlineData("036000291452", "00036000291452")]
    [InlineData("0036000291452", "00036000291452")]
    [InlineData("96385074", "00000096385074")]
    [InlineData("ph-0099", "PH-0099")]
    [InlineData("12345", "12345")] // not a GTIN length
    public void Equal_barcodes_have_one_normalized_form(string code, string expected) => Barcode.Normalize(code).Should().Be(expected);

    [Theory] // US-03-17-AC1, TS-03-090: check digits of GS1
    [InlineData(20, 1, "2000000000015")]
    [InlineData(29, 2, "2900000000025")]
    [InlineData(20, 1234567890, "2012345678903")]
    [InlineData(21, Barcode.MaxNumber, "2199999999995")]
    public void Generated_barcodes_are_valid_EAN_13(int prefix, long number, string expected)
    {
        Barcode.Generated(prefix, number).Should().Be(expected);
        Barcode.Validate(expected, Barcode.Gtin).Should().BeNull();
    }

    [Fact] // US-03-06 edge case: whitespace and Arabic-Indic digits
    public void Typed_input_is_cleaned() => Barcode.Clean("  ٥٩٠١٢٣٤١٢٣٤٥٧\n").Should().Be("5901234123457");
}
