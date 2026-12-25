using System.Globalization;

namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>How batch numbers and expiry dates are written, shared by every document that brings stock in.</summary>
public static class BatchFormat
{
    /// <summary>Trimmed, Latin letters in upper case and digits as 0–9, so the same printed number is always the same text (BR-04-004).</summary>
    public static string NormalizeNumber(string? text) => LatinDigits(text).Trim().ToUpperInvariant();

    /// <summary>VR-04-002 for a normalized number: 1 to 40 letters, digits, hyphens, slashes or dots.</summary>
    public static bool IsValidNumber(string number)
    {
        ArgumentNullException.ThrowIfNull(number);
        return number.Length is >= 1 and <= 40 && number.All(c => char.IsLetterOrDigit(c) || c is '-' or '/' or '.');
    }

    /// <summary>
    /// Reads <c>2027-03-31</c>, or a month and year such as <c>03/2027</c>, which means the last day of that month
    /// (BR-04-003). Null when the text is not a date.
    /// </summary>
    public static DateOnly? ParseExpiry(string? text)
    {
        var value = LatinDigits(text).Trim();
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        return DateOnly.TryParseExact(value, ["MM/yyyy", "M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month))
            : null;
    }

    /// <summary>The text with Arabic-Indic digits written as 0–9.</summary>
    public static string LatinDigits(string? text)
        => string.Concat((text ?? "").Select(c => CharUnicodeInfo.GetDecimalDigitValue(c) is >= 0 and var digit ? (char)('0' + digit) : c));
}
