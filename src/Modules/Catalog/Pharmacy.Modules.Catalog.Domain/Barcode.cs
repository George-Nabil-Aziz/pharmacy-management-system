using System.Globalization;
using System.Text.RegularExpressions;

namespace Pharmacy.Modules.Catalog.Domain;

/// <summary>Barcode rules (US-03-06): GS1 check digit, internal codes, and the normalized form that decides equality.</summary>
public static partial class Barcode
{
    public const string Gtin = "Gtin";
    public const string Internal = "Internal";
    public const int MaxPerMedicine = 10;
    public const string InvalidFormat = "CATALOG.BARCODE_INVALID_FORMAT";
    public const string InvalidChecksum = "CATALOG.BARCODE_INVALID_CHECKSUM";

    public static IReadOnlyList<string> Formats { get; } = [Gtin, Internal];

    [GeneratedRegex(@"^([0-9]{8}|[0-9]{12,14})\z")]
    private static partial Regex GtinPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,32}\z")]
    private static partial Regex InternalPattern();

    /// <summary>Trims scanned or typed input and turns Arabic-Indic digits into 0-9.</summary>
    public static string Clean(string? input)
        => string.Concat((input ?? "").Trim().Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c));

    /// <summary>Error code of an invalid barcode, or null.</summary>
    public static string? Validate(string code, string format)
    {
        if (format == Internal)
        {
            return InternalPattern().IsMatch(code) ? null : InvalidFormat;
        }

        return !GtinPattern().IsMatch(code) ? InvalidFormat : HasValidCheckDigit(code) ? null : InvalidChecksum;
    }

    /// <summary>
    /// Codes with the length of a GTIN become 14 digits, so UPC-A and EAN-13 forms of one number are equal, also when
    /// one of them was entered as an internal code. Other codes are compared in upper case.
    /// </summary>
    public static string Normalize(string code) => GtinPattern().IsMatch(code) ? code.PadLeft(14, '0') : code.ToUpperInvariant();

    public const int MinPrefix = 20;
    public const int MaxPrefix = 29;

    /// <summary>The last number of ten digits.</summary>
    public const long MaxNumber = 9_999_999_999;

    /// <summary>
    /// An EAN-13 of the pharmacy itself (US-03-17): a prefix that GS1 keeps for use inside a company (BR-03-020), the number and
    /// the check digit. It is an internal code, never a GTIN.
    /// </summary>
    public static string Generated(int prefix, long number)
    {
        var digits = string.Create(CultureInfo.InvariantCulture, $"{prefix:D2}{number:D10}");
        return digits + (10 - WeightedSum(digits + "0") % 10) % 10;
    }

    private static bool HasValidCheckDigit(string digits) => WeightedSum(digits) % 10 == 0;

    // GS1 mod 10: from the right, weights 1 (check digit), 3, 1, 3 ... sum to a multiple of 10.
    private static int WeightedSum(string digits) => digits.Reverse().Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum();
}
