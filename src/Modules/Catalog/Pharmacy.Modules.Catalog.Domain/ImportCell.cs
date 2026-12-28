using System.Globalization;
using System.Text.RegularExpressions;

namespace Pharmacy.Modules.Catalog.Domain;

/// <summary>
/// What a cell of an import file means (SPEC-03 §8.6). A spreadsheet changes values without a word: it shortens long numbers, turns
/// 10/5 into a date and loses zeros and Arabic letters. Such a value is refused with its own reason, because a guess would be wrong data.
/// </summary>
public static partial class ImportCell
{
    public const string Damaged = "CATALOG.IMPORT_CELL_DAMAGED";
    public const string TextLost = "CATALOG.IMPORT_TEXT_LOST";
    public const string DateInCell = "CATALOG.IMPORT_DATE_IN_CELL";
    public const string NumberInvalid = "CATALOG.IMPORT_NUMBER_INVALID";
    public const string BarcodeShortened = "CATALOG.IMPORT_BARCODE_SHORTENED";
    public const string BarcodeLength = "CATALOG.IMPORT_BARCODE_LENGTH";
    public const string IngredientsInvalid = "CATALOG.IMPORT_INGREDIENTS_INVALID";
    private const string InternalPrefix = "INT:";
    private const string Months = "jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec|يناير|فبراير|مارس|[أإا]بريل|مايو|يونيو|يوليو|[أا]غسطس|سبتمبر|[أا]كتوبر|نوفمبر|ديسمبر";

    [GeneratedRegex(@"^#(N/A|REF!|NAME\?|VALUE!|DIV/0!|NUM!|NULL!|SPILL!|CALC!|#+)\z", RegexOptions.IgnoreCase)]
    private static partial Regex SpreadsheetError();

    [GeneratedRegex(@"^([0-9]{1,2}[-/](" + Months + @")\p{L}*([-/ ][0-9]{2,4})?|(" + Months + @")\p{L}*[-/ ][0-9]{1,4}|[0-9]{1,2}[-/][0-9]{1,2}[-/][0-9]{4}|[0-9]{4}[-/][0-9]{1,2}[-/][0-9]{1,2})( [0-9:]+)?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Date();

    [GeneratedRegex(@"^[0-9]+([.,][0-9]+)?E\+?[0-9]+\z", RegexOptions.IgnoreCase)]
    private static partial Regex ShortenedNumber();

    /// <summary>What a program makes of a barcode that it took for a number: <c>6224000123456.0</c>.</summary>
    [GeneratedRegex(@"^[0-9]+[.,][0-9]*\z")]
    private static partial Regex Decimal();

    /// <summary>Why no cell may have this value, or null.</summary>
    public static string? Damage(string cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return SpreadsheetError().IsMatch(cell) ? Damaged
            : cell.Contains("???", StringComparison.Ordinal) || cell.AsSpan().ContainsAny('\uFFFD', '\uFFFE', '\uFFFF') ? TextLost
            : null;
    }

    /// <summary>True for what a spreadsheet makes of 10/5 or 5-10. Only for columns that never hold a date.</summary>
    public static bool IsDate(string cell) => Date().IsMatch(Barcode.Clean(cell));

    /// <summary>A number with a point: <c>12,50</c> and <c>1,250</c> could mean two things.</summary>
    public static decimal? Number(string cell)
        => decimal.TryParse(Digits(cell), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>A whole number, without a point: <c>1.000</c> could mean a thousand.</summary>
    public static int? Whole(string cell)
        => int.TryParse(Digits(cell), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    public static bool? YesNo(string cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return cell.ToUpperInvariant() switch
        {
            "TRUE" or "YES" or "1" or "نعم" => true,
            "FALSE" or "NO" or "0" or "لا" => false,
            _ => null,
        };
    }

    /// <summary>The value of a list as it is stored, whatever the case of its letters.</summary>
    public static string? OneOf(string cell, IReadOnlyList<string> values) => values.FirstOrDefault(v => v.Equals(cell, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Barcodes separated by semicolons. Digits are a barcode of the manufacturer; <c>INT:</c> before a code makes it one of the
    /// pharmacy, also when it consists of digits.
    /// </summary>
    public static (IReadOnlyList<(string Code, string Format)> Barcodes, string? Error) Barcodes(string cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        var found = new List<(string Code, string Format)>();
        foreach (var part in Parts(cell))
        {
            var isInternal = part.StartsWith(InternalPrefix, StringComparison.OrdinalIgnoreCase);
            var code = Barcode.Clean(isInternal ? part[InternalPrefix.Length..] : part);
            var digits = !isInternal && code.All(char.IsAsciiDigit);
            var error = isInternal ? null
                : ShortenedNumber().IsMatch(code) ? BarcodeShortened
                : IsDate(code) ? DateInCell
                : (digits && code.Length is not (8 or 12 or 13 or 14)) || Decimal().IsMatch(code) ? BarcodeLength
                : null;
            var format = digits ? Barcode.Gtin : Barcode.Internal;
            if ((error ?? Barcode.Validate(code, format)) is { } invalid)
            {
                return ([], invalid);
            }

            found.Add((code, format));
        }

        return (found, null);
    }

    /// <summary><c>Name:Value:Unit;Name:Value:Unit</c>, or null when it is written in another way.</summary>
    public static IReadOnlyList<(string Name, Strength Strength)>? Ingredients(string cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        var found = new List<(string, Strength)>();
        foreach (var part in Parts(cell))
        {
            var fields = part.Split(':', StringSplitOptions.TrimEntries);
            var name = string.Join(':', fields[..^Math.Min(2, fields.Length)]);
            if (fields.Length < 3 || TextNormalizer.Normalize(name).Length == 0 || Number(fields[^2]) is not { } value || OneOf(fields[^1], Composition.StrengthUnits) is not { } unit)
            {
                return null;
            }

            found.Add((name, new Strength(value, unit)));
        }

        return found;
    }

    private static string[] Parts(string cell) => cell.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Digits(string cell) => Barcode.Clean(cell).Replace('٫', '.');
}
