using System.Globalization;
using System.Text;

namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>CSV files as Excel writes and reads them (RFC 4180).</summary>
public static class Csv
{
    /// <summary>
    /// One line. A text that a spreadsheet would run as a formula gets an apostrophe in front (SPEC-04 §17); numbers and dates
    /// are written in the invariant culture.
    /// </summary>
    public static string Line(params IReadOnlyList<object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return string.Join(',', fields.Select(Field)) + "\r\n";
    }

    private static string Field(object? value)
    {
        if (value is not string text)
        {
            return value is DateOnly date ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        text = text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + text : text;
        return text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : new StringBuilder(text).Replace("\"", "\"\"").Insert(0, '"').Append('"').ToString();
    }
}
