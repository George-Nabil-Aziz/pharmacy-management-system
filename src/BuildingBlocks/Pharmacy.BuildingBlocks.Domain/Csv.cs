using System.Globalization;
using System.Text;

namespace Pharmacy.BuildingBlocks.Domain;

/// <summary>CSV files as Excel writes and reads them (RFC 4180).</summary>
public static class Csv
{
    /// <summary>
    /// One line. A text that a spreadsheet would run as a formula gets an apostrophe in front (SPEC-04 §17, SPEC-09 FR-09-041); numbers and dates
    /// are written in the invariant culture.
    /// </summary>
    public static string Line(params IReadOnlyList<object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return string.Join(',', fields.Select(Field)) + "\r\n";
    }

    /// <summary>
    /// The fields of every line that is not empty. The separator is the comma, or the semicolon that Excel writes when the
    /// comma is the decimal separator of the computer; the first line decides. Null when a quoted field never ends.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>>? Parse(string text) => ParseRows(text)?.Select(r => r.Fields).ToList();

    /// <summary>
    /// Like <see cref="Parse"/>, with the number of the row as a spreadsheet shows it: empty rows count, a line break inside a field does not.
    /// Reading stops one row after <paramref name="maxRows"/>, so a file with millions of tiny rows cannot fill the memory.
    /// </summary>
    public static IReadOnlyList<(int Row, IReadOnlyList<string> Fields)>? ParseRows(string text, int maxRows = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(text);
        var header = text.AsSpan(0, text.IndexOf('\n', StringComparison.Ordinal) is >= 0 and var end ? end : text.Length);
        var separator = header.Contains(';') && !header.Contains(',') ? ';' : ',';
        var (lines, fields, field, quoted, row) = (new List<(int, IReadOnlyList<string>)>(), new List<string>(), new StringBuilder(), false, 0);
        void EndLine()
        {
            fields.Add(field.ToString());
            field.Clear();
            row++;
            if (fields.Exists(f => f.Trim().Length > 0))
            {
                lines.Add((row, fields));
            }

            fields = [];
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted && c == '"' && i + 1 < text.Length && text[i + 1] == '"')
            {
                field.Append('"');
                i++;
            }
            else if (c == '"' && (quoted || field.Length == 0))
            {
                quoted = !quoted;
            }
            else if (!quoted && c == separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else if (!quoted && c == '\n')
            {
                EndLine();
                if (lines.Count > maxRows)
                {
                    return lines;
                }
            }
            else if (quoted || c != '\r')
            {
                field.Append(c);
            }
        }

        EndLine();
        return quoted ? null : lines;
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
