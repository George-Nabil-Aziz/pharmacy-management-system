using System.Text.Json.Serialization;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>Query parameters of every report (US-09-01, US-09-18).</summary>
/// <param name="Sort">The key of a column, with <c>-</c> for descending.</param>
/// <param name="Format"><c>json</c> (default) or <c>csv</c>, which has all rows and needs <c>reports.export</c>.</param>
/// <param name="Lang">Language of the CSV headers: <c>ar</c> or <c>en</c> (default).</param>
public sealed record ReportQuery(string? Preset, DateOnly? From, DateOnly? To, string? Sort, int? Page, int? PageSize, string? Format, string? Lang)
{
    /// <summary>The date of a report that shows how things stood on one day; without it today. Only such a report reads it from the request.</summary>
    public DateOnly? AsOf { get; init; }
}

/// <param name="Branch">Null for all branches together, which only the supplier aging allows.</param>
/// <param name="Today">The current business date of the branch.</param>
/// <param name="Period">For a report of one day only that day; for a report of the present stock today.</param>
public sealed record ReportScope(Guid OrganizationId, Guid? Branch, string TimeZone, DateOnly Today, ReportPeriod Period)
{
    public Guid BranchId => Branch!.Value;
}

/// <param name="Key">Name of the field in the JSON answer, used to sort.</param>
/// <param name="Value">A text, number or date. Texts that look like a formula are made harmless when the file is written.</param>
/// <param name="SortOnly">Not in the file.</param>
public sealed record ReportColumn<TRow>(string Key, string En, string Ar, Func<TRow, object?> Value, bool SortOnly = false);

/// <summary>A line below the rows of a CSV file. What cannot be added up is null in <paramref name="Cells"/>.</summary>
public sealed record TotalLine<TRow>(string En, string Ar, TRow Cells);

/// <param name="Rows">All rows; paging and sorting follow.</param>
/// <param name="Totals">Over all rows, for the JSON answer.</param>
/// <param name="TotalLines">The same totals for the CSV file.</param>
public sealed record ReportResult<TRow>(IReadOnlyList<TRow> Rows, object Totals, IReadOnlyList<TotalLine<TRow>> TotalLines)
    where TRow : class
{
    /// <summary>For totals with the fields of a row.</summary>
    public ReportResult(IReadOnlyList<TRow> rows, TRow totals) : this(rows, totals, [new("Total", "الإجمالي", totals)])
    {
    }
}

/// <param name="Name">For the metadata, the audit log and the name of the file.</param>
/// <param name="OfPeriod">False for a report of the present stock, which takes no dates, and for one with <paramref name="OfOneDay"/>.</param>
/// <param name="OfOneDay">True for a report that takes one date, today or in the past.</param>
public sealed record ReportDefinition<TRow>(string Name, bool OfPeriod, IReadOnlyList<ReportColumn<TRow>> Columns, bool OfOneDay = false)
    where TRow : class;

/// <param name="BranchId">Null for all branches together.</param>
/// <param name="From">Null for a report of the present stock.</param>
/// <param name="AsOf">Only in a report of one day.</param>
/// <param name="DataAsOf">The figures contain everything that was committed until then.</param>
public sealed record ReportMeta(
    string Report, Guid? BranchId, DateOnly BusinessDate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? From,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? To,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Preset,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? AsOf,
    string TimeZone, string Currency, DateTimeOffset GeneratedAt, DateTimeOffset DataAsOf);

public sealed record MedicineRef(Guid Id, string Code, string NameEn, string? NameAr)
{
    public static MedicineRef Of(CatalogMedicine m) => new(m.Id, m.Code, m.TradeNameEn, m.TradeNameAr);
}

/// <param name="Class"><c>Sellable</c>, <c>DoNotSellWindow</c>, <c>Expired</c> or <c>Quarantined</c>.</param>
public sealed record BatchRef(Guid Id, string BatchNumber, DateOnly ExpiryDate, string Class, decimal UnitCost)
{
    public static BatchRef Of(BatchOnHand b) => new(b.BatchId, b.BatchNumber, b.ExpiryDate, b.Class, b.UnitCost);
}

/// <summary>The present category of the medicine (OD-09-07).</summary>
public sealed record CategoryRef(Guid Id, string NameEn, string? NameAr)
{
    public static CategoryRef Of(CatalogMedicine m) => new(m.CategoryId, m.CategoryNameEn, m.CategoryNameAr);
}

/// <summary>How the rows of a report are grouped, with the columns that name a group.</summary>
internal static class Group
{
    public const string Medicine = "medicine";
    public const string Category = "category";

    public static IReadOnlyList<ReportColumn<TRow>> MedicineColumns<TRow>(Func<TRow, MedicineRef?> medicine) =>
    [
        new("medicineCode", "Medicine code", "كود الدواء", r => medicine(r)?.Code),
        new("medicineNameEn", "Medicine", "الدواء بالإنجليزية", r => medicine(r)?.NameEn),
        new("medicineNameAr", "Medicine in Arabic", "الدواء", r => medicine(r)?.NameAr),
    ];

    public static IReadOnlyList<ReportColumn<TRow>> CategoryColumns<TRow>(Func<TRow, CategoryRef?> category) =>
    [
        new("categoryNameEn", "Category", "التصنيف بالإنجليزية", r => category(r)?.NameEn),
        new("categoryNameAr", "Category in Arabic", "التصنيف", r => category(r)?.NameAr),
    ];
}
