using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Tests;

/// <summary>US-03-14-AC2, SPEC-03 §8.6: what a cell means, and what a spreadsheet did to it.</summary>
public class ImportCellTests
{
    [Theory]
    [InlineData("12.50", 12.5)]
    [InlineData("١٢٫٥", 12.5)]
    [InlineData("-3", -3.0)]
    [InlineData("12,50", null)]
    [InlineData("1,250", null)]
    [InlineData("1.250,00", null)]
    [InlineData("12.50 EGP", null)]
    [InlineData("1E+3", null)]
    [InlineData("1 250", null)]
    [InlineData("99999999999999999999999999999999", null)]
    public void Only_a_point_separates_decimals(string cell, double? value) => ImportCell.Number(cell).Should().Be((decimal?)value);

    [Theory]
    [InlineData("24", 24)]
    [InlineData("٢٤", 24)]
    [InlineData("24.0", null)]
    [InlineData("1.000", null)] // a thousand in some countries
    [InlineData("3000000000", null)]
    public void A_whole_number_has_no_point(string cell, int? value) => ImportCell.Whole(cell).Should().Be(value);

    [Theory]
    [InlineData("#N/A", ImportCell.Damaged)]
    [InlineData("#NAME?", ImportCell.Damaged)]
    [InlineData("########", ImportCell.Damaged)] // a column that was too narrow
    [InlineData("?????? 500", ImportCell.TextLost)] // saved without UTF-8
    [InlineData("Is it new?", null)]
    [InlineData("#1 cream", null)]
    [InlineData("بنادول", null)]
    public void A_value_that_a_spreadsheet_lost_is_recognised(string cell, string? error) => ImportCell.Damage(cell).Should().Be(error);

    [Theory]
    [InlineData(0xFFFD)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    public void A_code_that_is_no_character_is_lost_text(int code) => ImportCell.Damage("Panadol" + (char)code).Should().Be(ImportCell.TextLost);

    [Theory]
    [InlineData("10-May", true)]
    [InlineData("May-10", true)]
    [InlineData("05-Oct-26", true)]
    [InlineData("10/5/2026", true)]
    [InlineData("2026-05-10", true)]
    [InlineData("2026-05-10 00:00", true)]
    [InlineData("٠٥-أكتوبر", true)]
    [InlineData("10-مايو", true)]
    [InlineData("500 mg", false)]
    [InlineData("10 mcg", false)]
    [InlineData("5/160/25", false)]
    [InlineData("5/10 mg", false)]
    [InlineData("MED-000012", false)]
    public void A_strength_or_code_that_became_a_date_is_recognised(string cell, bool date) => ImportCell.IsDate(cell).Should().Be(date);

    [Theory]
    [InlineData("4006381333931", "4006381333931 Gtin")]
    [InlineData(" ٤٠٠٦٣٨١٣٣٣٩٣١ ; 036000291452;", "4006381333931 Gtin,036000291452 Gtin")]
    [InlineData("SHELF-77;int:1234;INT:4006381333932", "SHELF-77 Internal,1234 Internal,4006381333932 Internal")]
    [InlineData("4006381333932", Barcode.InvalidChecksum)]
    [InlineData("36000291452", ImportCell.BarcodeLength)] // the zero at the start was lost
    [InlineData("1234", ImportCell.BarcodeLength)]
    [InlineData("4.00638E+12", ImportCell.BarcodeShortened)]
    [InlineData("4,00638E+12", ImportCell.BarcodeShortened)]
    [InlineData("4E12", ImportCell.BarcodeShortened)]
    [InlineData("10-May", ImportCell.DateInCell)]
    [InlineData("4006381333931.0", ImportCell.BarcodeLength)] // written as a number by another program
    [InlineData("4006381333931.", ImportCell.BarcodeLength)]
    [InlineData("4006381333931,00", ImportCell.BarcodeLength)]
    [InlineData("INT:12.5", "12.5 Internal")]
    [InlineData("two words", Barcode.InvalidFormat)]
    [InlineData("INT:", Barcode.InvalidFormat)]
    public void Barcodes_are_never_guessed(string cell, string expected)
    {
        var (barcodes, error) = ImportCell.Barcodes(cell);
        (error ?? string.Join(',', barcodes.Select(b => $"{b.Code} {b.Format}"))).Should().Be(expected);
    }

    [Theory]
    [InlineData("Paracetamol:500:mg; Caffeine : 65 : MG ;", "Paracetamol 500 mg,Caffeine 65 mg")]
    [InlineData("Vitamin B:12:2.5:mcg", "Vitamin B:12 2.5 mcg")]
    [InlineData("Paracetamol 500 mg", null)]
    [InlineData("Paracetamol:500", null)]
    [InlineData("Paracetamol:0,5:mg", null)]
    [InlineData("Paracetamol:500:spoon", null)]
    [InlineData(":500:mg", null)]
    public void Ingredients_have_a_name_a_value_and_a_unit(string cell, string? expected)
        => (ImportCell.Ingredients(cell) is { } found ? string.Join(',', found.Select(i => FormattableString.Invariant($"{i.Name} {i.Strength.Value} {i.Strength.Unit}"))) : null).Should().Be(expected);

    [Theory]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("نعم", true)]
    [InlineData("لا", false)]
    [InlineData("0", false)]
    [InlineData("maybe", null)]
    public void Yes_and_no(string cell, bool? value) => ImportCell.YesNo(cell).Should().Be(value);
}
