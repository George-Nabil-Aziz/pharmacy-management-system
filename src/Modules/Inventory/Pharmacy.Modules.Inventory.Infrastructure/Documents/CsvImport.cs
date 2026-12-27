using System.Globalization;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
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

    private readonly CsvUpload _file;
    private readonly List<RowError> _errors = [];

    private CsvImport(CsvUpload file) => (_file, Rows) = (file, [.. Enumerable.Range(0, file.Count).Select(row => file[row])]);

    /// <summary>The data rows, without empty ones.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; }

    /// <summary>Reads the form field <c>file</c>. Columns may be in any order; an unknown one is refused, so that no data is lost silently.</summary>
    public static async Task<Result<CsvImport>> ReadAsync(HttpRequest request, IReadOnlyList<string> required, IReadOnlyList<string> optional, CancellationToken ct)
    {
        var (file, refusal) = await CsvUpload.ReadAsync(request, required, optional, MaxBytes, MaxRows, ct);
        if (file is null)
        {
            return Result<CsvImport>.Failure(InventoryErrors.ImportFileInvalid(refusal!.Problem switch
            {
                CsvProblem.IncompleteUpload => "The upload is not complete.",
                CsvProblem.Empty => "The file is missing or empty.",
                CsvProblem.TooLarge => "The file is larger than 5 MB.",
                CsvProblem.UnknownColumn or CsvProblem.RepeatedColumn => $"The column '{refusal.Column}' is unknown or repeated.",
                CsvProblem.MissingColumn => $"The column '{refusal.Column}' is missing.",
                CsvProblem.NoRows or CsvProblem.TooManyRows => "The file must have 1 to 5,000 data rows.",
                _ => "The file is not a CSV file in UTF-8.",
            }));
        }

        var import = new CsvImport(file);
        for (var row = 0; row < import.Rows.Count; row++)
        {
            import.AddIf(file.HasStrayCell(row), row, "", "INVENTORY.IMPORT_COLUMN_COUNT");
        }

        return Result<CsvImport>.Success(import);
    }

    /// <summary>The trimmed text of a cell with 0–9 digits; empty when the cell or the column is missing.</summary>
    public string Text(int row, string column) => BatchFormat.LatinDigits(_file.Text(row, column));

    public int? Whole(int row, string column)
        => int.TryParse(Text(row, column), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Only a point separates decimals: <c>12,50</c> could mean two things.</summary>
    public decimal? Number(int row, string column)
        => decimal.TryParse(Text(row, column), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    public void AddIf(bool invalid, int row, string column, string code)
    {
        if (invalid)
        {
            _errors.Add(new RowError(_file.Number(row), column, code));
        }
    }

    public Error? ToError() => _errors.Count == 0 ? null : InventoryErrors.ImportValidationFailed([.. _errors.OrderBy(e => e.Row).Take(MaxListedErrors)], _errors.Count);
}
