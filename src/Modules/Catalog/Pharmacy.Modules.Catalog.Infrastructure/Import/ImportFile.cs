using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

/// <summary>The columns of an import file (SPEC-03 §8.6) and its template.</summary>
internal static class ImportFile
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxRows = 20_000;

    /// <summary>Code of the example in the template. A row with this code is refused, so nobody imports the example.</summary>
    public const string ExampleCode = "EXAMPLE";

    /// <summary>Every column with the value of the example; <c>true</c> marks the ones that a file must have.</summary>
    private static readonly (string Name, bool Required, string Example)[] Columns =
    [
        ("code", false, ExampleCode), ("tradeNameEn", true, "Example 500 mg tablets"), ("tradeNameAr", false, "مثال 500 مجم أقراص"), ("genericName", false, "Paracetamol"),
        ("category", true, "Medicines > Painkillers"), ("manufacturer", false, "Example Pharma"), ("dosageForm", true, "Tablet"), ("strengthText", false, ""), ("ingredients", false, "Paracetamol:500:mg"),
        ("packSize", true, "20"), ("baseUnitNameEn", true, "tablet"), ("baseUnitNameAr", false, "قرص"), ("allowSplitPack", false, "TRUE"), ("prescriptionClass", false, "OTC"), ("taxCategory", false, "DEFAULT"),
        ("storageCondition", false, "RoomTemperature"), ("protectFromLight", false, "FALSE"), ("storageInstructionsEn", false, ""), ("storageInstructionsAr", false, ""), ("defaultMinStock", false, "40"),
        ("barcodes", false, "4006381333931"), ("sellingPrice", true, "45.50"), ("baseUnitPrice", false, ""), ("lastPurchaseCost", false, "1.75"), ("descriptionEn", false, ""), ("descriptionAr", false, ""), ("status", false, "Active"),
    ];

    public static IReadOnlyList<string> Required { get; } = [.. Columns.Where(c => c.Required).Select(c => c.Name)];

    public static IReadOnlyList<string> Optional { get; } = [.. Columns.Where(c => !c.Required).Select(c => c.Name)];

    /// <summary>In the order of the template.</summary>
    public static IReadOnlyList<string> AllColumns { get; } = [.. Columns.Select(c => c.Name)];

    public static string Template { get; } = Csv.Line([.. Columns.Select(c => c.Name)]) + Csv.Line([.. Columns.Select(c => c.Example)]);

    /// <summary>The answer for a file that is not a table of these columns. The reason is a word, because the page explains it in the language of the user.</summary>
    public static Error Refusal(CsvRefusal refusal)
    {
        var details = new Dictionary<string, object?> { ["reason"] = char.ToLowerInvariant(refusal.Problem.ToString()[0]) + refusal.Problem.ToString()[1..] };
        if (refusal.Column is not null)
        {
            details["column"] = refusal.Column;
        }

        return refusal.Problem switch
        {
            CsvProblem.TooLarge => new Error("CATALOG.IMPORT_FILE_TOO_LARGE", "The file is larger than 10 MB.", ErrorKind.PayloadTooLarge),
            CsvProblem.TooManyRows => new Error("CATALOG.IMPORT_TOO_MANY_ROWS", "The file has more than 20,000 rows.", ErrorKind.Unprocessable),
            _ => new Error("CATALOG.IMPORT_FILE_INVALID", "The file cannot be read as a CSV file with the columns of the template.", ErrorKind.Validation, Extensions: details),
        };
    }
}

/// <param name="Column">Empty when the whole row is wrong.</param>
/// <param name="Value">What the cell contained.</param>
/// <param name="OtherRow">The row of the file that this one contradicts.</param>
/// <param name="Medicine">Code of the medicine that this row contradicts.</param>
public sealed record RowProblem(string Column, string Code, string? Value, int? OtherRow = null, string? Medicine = null);

/// <summary>A row of the file: its cells, and what is wrong with them.</summary>
internal sealed class ImportRow(CsvUpload file, int index)
{
    private const int MaxValueLength = 100;

    // These never hold a date, so a date there is something else that a spreadsheet changed.
    private static readonly string[] NoDates = ["code", "strengthText"];

    private readonly List<RowProblem> _problems = [];

    public int Number => file.Number(index);

    /// <summary>In the order of the columns. Each column has one: a second one would only follow from the first.</summary>
    public IReadOnlyList<RowProblem> Problems => [.. _problems.OrderBy(p => file.Position(p.Column))];

    public bool IsValid => _problems.Count == 0;

    /// <summary>The cells are not in their columns, or the row means two medicines: more messages would only confuse.</summary>
    public bool IsUnusable { get; private set; }

    public string? Code { get; private set; }

    public IReadOnlyList<(string Code, string Format)> Barcodes { get; private set; } = [];

    /// <summary>The trimmed cell, or null when it is empty, missing or already refused.</summary>
    public string? this[string column] => IsRefused(column) || file.Text(index, column) is not { Length: > 0 } text ? null : text;

    /// <summary>Reads the cells that do not depend on what is stored.</summary>
    public void Read()
    {
        if (file[index].Count > file.Width || file.HasStrayCell(index))
        {
            RefuseAll("", "CATALOG.IMPORT_COLUMN_COUNT");
            return;
        }

        foreach (var column in ImportFile.Required.Concat(ImportFile.Optional))
        {
            if (this[column] is { } cell && (ImportCell.Damage(cell) ?? (NoDates.Contains(column) && ImportCell.IsDate(cell) ? ImportCell.DateInCell : null)) is { } damage)
            {
                Refuse(column, damage);
            }
        }

        Code = this["code"] is { } code ? Barcode.Clean(code).ToUpperInvariant() : null;
        if (Code == ImportFile.ExampleCode)
        {
            Refuse("code", "CATALOG.IMPORT_EXAMPLE_ROW");
        }

        if (this["barcodes"] is { } barcodes)
        {
            (Barcodes, var error) = ImportCell.Barcodes(barcodes);
            if (error is not null)
            {
                Refuse("barcodes", error);
            }
        }

        if (Code is null && Barcodes.Count == 0 && !IsRefused("code") && !IsRefused("barcodes"))
        {
            Refuse(file.Has("barcodes") ? "barcodes" : "code", "CATALOG.IMPORT_KEY_REQUIRED");
        }
    }

    public decimal? Decimal(string column) => Value(column, ImportCell.Number, ImportCell.NumberInvalid);

    public int? Whole(string column) => Value(column, ImportCell.Whole, ImportCell.NumberInvalid);

    public bool? YesNo(string column) => Value(column, ImportCell.YesNo, "COMMON.INVALID_ENUM");

    public string? OneOf(string column, IReadOnlyList<string> values)
    {
        var value = this[column] is { } cell ? ImportCell.OneOf(cell, values) : null;
        RefuseIf(value is null && this[column] is not null, column, "COMMON.INVALID_ENUM");
        return value;
    }

    public void Refuse(string column, string code, int? otherRow = null, string? medicine = null)
    {
        if (!IsRefused(column))
        {
            var text = column == "lastPurchaseCost" ? "" : file.Text(index, column); // others who may read the report may not see costs (BR-03-021)
            _problems.Add(new RowProblem(column, code, text.Length > MaxValueLength ? text[..MaxValueLength] + "…" : text.Length == 0 ? null : text, otherRow, medicine));
        }
    }

    public void RefuseAll(string column, string code)
    {
        IsUnusable = true;
        Refuse(column, code);
    }

    public void RefuseIf(bool invalid, string column, string code)
    {
        if (invalid)
        {
            Refuse(column, code);
        }
    }

    private bool IsRefused(string column) => _problems.Exists(p => p.Column == column);

    private T? Value<T>(string column, Func<string, T?> read, string code)
        where T : struct
    {
        if (this[column] is not { } cell)
        {
            return null;
        }

        var value = read(cell);
        RefuseIf(value is null, column, ImportCell.IsDate(cell) ? ImportCell.DateInCell : code);
        return value;
    }
}
