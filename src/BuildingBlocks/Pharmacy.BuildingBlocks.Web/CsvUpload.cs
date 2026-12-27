using System.Text;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>Why a file could not be read as a table of known columns.</summary>
public enum CsvProblem
{
    IncompleteUpload,
    Empty,
    TooLarge,
    NotCsv,
    UnknownColumn,
    RepeatedColumn,
    MissingColumn,
    NoRows,
    TooManyRows,
}

/// <param name="Column">The column that is unknown, repeated or missing.</param>
public sealed record CsvRefusal(CsvProblem Problem, string? Column = null);

/// <summary>An uploaded CSV file with known columns, for every import. Each import decides what the cells mean and how a refusal is told.</summary>
public sealed class CsvUpload
{
    private readonly Dictionary<string, int> _columns;
    private readonly IReadOnlyList<(int Row, IReadOnlyList<string> Fields)> _rows;

    private CsvUpload(Dictionary<string, int> columns, int width, IReadOnlyList<(int Row, IReadOnlyList<string> Fields)> rows, string fileName)
        => (_columns, Width, _rows, FileName) = (columns, width, rows, fileName);

    /// <summary>The number of data rows, without empty ones.</summary>
    public int Count => _rows.Count;

    /// <summary>The number of cells of the header.</summary>
    public int Width { get; }

    public string FileName { get; }

    /// <summary>The cells of a data row.</summary>
    public IReadOnlyList<string> this[int row] => _rows[row].Fields;

    /// <summary>The number of a data row as the spreadsheet counts: the header is row 1.</summary>
    public int Number(int row) => _rows[row].Row;

    public bool Has(string column) => _columns.ContainsKey(column);

    /// <summary>The place of a column in the file, from 0; -1 when the file does not have it.</summary>
    public int Position(string column) => _columns.GetValueOrDefault(column, -1);

    /// <summary>The trimmed text of a cell; empty when the cell or the column is missing.</summary>
    public string Text(int row, string column) => _columns.TryGetValue(column, out var index) && index < this[row].Count ? this[row][index].Trim() : "";

    /// <summary>True when a cell with a value belongs to no column: <c>12,50</c> without quotes is two cells, and everything after it is in the wrong column.</summary>
    public bool HasStrayCell(int row) => this[row].Where((cell, i) => cell.Trim().Length > 0 && !_columns.ContainsValue(i)).Any();

    /// <summary>Reads the form field <c>file</c>. Columns may be in any order; an unknown one is refused, so that no data is lost silently.</summary>
    public static async Task<(CsvUpload? File, CsvRefusal? Refusal)> ReadAsync(
        HttpRequest request, IReadOnlyList<string> required, IReadOnlyList<string> optional, int maxBytes, int maxRows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(optional);
        IFormFile? file;
        try
        {
            file = request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files.GetFile("file") : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return Refused(CsvProblem.IncompleteUpload);
        }

        if (file is null || file.Length == 0 || file.Length > maxBytes)
        {
            return Refused(file is null || file.Length == 0 ? CsvProblem.Empty : CsvProblem.TooLarge);
        }

        string text;
        try
        {
            using var stream = file.OpenReadStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, throwOnInvalidBytes: true));
            text = await reader.ReadToEndAsync(ct);
        }
        catch (DecoderFallbackException)
        {
            return Refused(CsvProblem.NotCsv);
        }

        if (text.Contains('\0', StringComparison.Ordinal) || Csv.ParseRows(text, maxRows + 1) is not { Count: > 0 } lines)
        {
            return Refused(CsvProblem.NotCsv);
        }

        var header = lines[0].Fields.Select(h => h.Trim()).ToList();
        var known = required.Concat(optional).ToList();
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            if (header[i].Length > 0 && (!known.Contains(header[i], StringComparer.OrdinalIgnoreCase) || !columns.TryAdd(header[i], i)))
            {
                return Refused(columns.ContainsKey(header[i]) ? CsvProblem.RepeatedColumn : CsvProblem.UnknownColumn, header[i]);
            }
        }

        if (required.FirstOrDefault(c => !columns.ContainsKey(c)) is { } missing)
        {
            return Refused(CsvProblem.MissingColumn, missing);
        }

        return lines.Count == 1 ? Refused(CsvProblem.NoRows)
            : lines.Count - 1 > maxRows ? Refused(CsvProblem.TooManyRows)
            : (new CsvUpload(columns, header.Count, [.. lines.Skip(1)], file.FileName), null);
    }

    private static (CsvUpload? File, CsvRefusal? Refusal) Refused(CsvProblem problem, string? column = null) => (null, new CsvRefusal(problem, column));
}
