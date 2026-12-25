using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

/// <param name="Row">As the spreadsheet counts: the header is row 1.</param>
public sealed record RowError(int Row, string Column, string Code);

/// <summary>An uploaded CSV file with known columns. Every wrong row is reported, and one wrong row refuses the whole file (FR-04-034).</summary>
internal sealed class CsvImport
{
    private const int MaxBytes = 5 * 1024 * 1024;
    private const int MaxRows = 5000;
    private const int MaxListedErrors = 1000;

    private readonly Dictionary<string, int> _columns;
    private readonly List<RowError> _errors = [];

    private readonly IReadOnlyList<int> _numbers; // the rows of the file

    private CsvImport(Dictionary<string, int> columns, IReadOnlyList<(int Row, IReadOnlyList<string> Fields)> rows)
        => (_columns, _numbers, Rows) = (columns, [.. rows.Select(r => r.Row)], [.. rows.Select(r => r.Fields)]);

    /// <summary>The data rows, without empty ones.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; }

    /// <summary>Reads the form field <c>file</c>. Columns may be in any order; an unknown one is refused, so that no data is lost silently.</summary>
    public static async Task<Result<CsvImport>> ReadAsync(HttpRequest request, IReadOnlyList<string> required, IReadOnlyList<string> optional, CancellationToken ct)
    {
        IFormFile? file;
        try
        {
            file = request.HasFormContentType ? (await request.ReadFormAsync(ct)).Files.GetFile("file") : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return Invalid("The upload is not complete.");
        }

        if (file is null || file.Length is 0 or > MaxBytes)
        {
            return Invalid(file is null || file.Length == 0 ? "The file is missing or empty." : "The file is larger than 5 MB.");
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
            return Invalid("The file is not a CSV file in UTF-8.");
        }

        if (text.Contains('\0', StringComparison.Ordinal) || Csv.ParseRows(text) is not { Count: > 0 } lines)
        {
            return Invalid("The file is not a CSV file in UTF-8.");
        }

        var header = lines[0].Fields.Select(h => h.Trim()).ToList();
        var known = required.Concat(optional).ToList();
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            if (header[i].Length > 0 && (!known.Contains(header[i], StringComparer.OrdinalIgnoreCase) || !columns.TryAdd(header[i], i)))
            {
                return Invalid($"The column '{header[i]}' is unknown or repeated.");
            }
        }

        if (required.FirstOrDefault(c => !columns.ContainsKey(c)) is { } missing)
        {
            return Invalid($"The column '{missing}' is missing.");
        }

        if (lines.Count - 1 is < 1 or > MaxRows)
        {
            return Invalid("The file must have 1 to 5,000 data rows.");
        }

        var import = new CsvImport(columns, [.. lines.Skip(1)]);
        for (var row = 0; row < import.Rows.Count; row++)
        {
            // 12,50 without quotes is two cells, and everything after it is in the wrong column.
            import.AddIf(import.Rows[row].Where((cell, i) => cell.Trim().Length > 0 && !columns.ContainsValue(i)).Any(), row, "", "INVENTORY.IMPORT_COLUMN_COUNT");
        }

        return Result<CsvImport>.Success(import);
    }

    /// <summary>The trimmed text of a cell with 0–9 digits; empty when the cell or the column is missing.</summary>
    public string Text(int row, string column)
        => _columns.TryGetValue(column, out var index) && index < Rows[row].Count ? BatchFormat.LatinDigits(Rows[row][index]).Trim() : "";

    public int? Whole(int row, string column)
        => int.TryParse(Text(row, column), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Only a point separates decimals: <c>12,50</c> could mean two things.</summary>
    public decimal? Number(int row, string column)
        => decimal.TryParse(Text(row, column), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    public void AddIf(bool invalid, int row, string column, string code)
    {
        if (invalid)
        {
            _errors.Add(new RowError(_numbers[row], column, code));
        }
    }

    public Error? ToError() => _errors.Count == 0 ? null : InventoryErrors.ImportValidationFailed([.. _errors.OrderBy(e => e.Row).Take(MaxListedErrors)], _errors.Count);

    private static Result<CsvImport> Invalid(string reason) => Result<CsvImport>.Failure(InventoryErrors.ImportFileInvalid(reason));
}
