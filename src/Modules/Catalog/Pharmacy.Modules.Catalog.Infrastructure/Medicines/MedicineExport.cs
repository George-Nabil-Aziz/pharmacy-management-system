using System.Text.Json;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.Import;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Either the file, or the export that a job works on because it is too large for a request.</summary>
public sealed record MedicineExportResult(byte[]? File, FileExportView? Queued);

/// <summary>
/// The medicines of a filter as a CSV file with the columns of the import template, so that it can be changed and imported again
/// (US-03-16, FR-03-038). The cost is there only for users who may see it.
/// </summary>
public sealed class MedicineFile(Db db) : IFileExportKind
{
    public const string FileName = "medicines.csv";
    public const string ContentType = "text/csv; charset=utf-8";
    private const string CostColumn = "lastPurchaseCost";
    private const string ReadCosts = "catalog.costs.read";

    /// <param name="WithCost">Decided when the file is asked for. A user who loses the permission afterwards does not get the file either.</param>
    internal sealed record Request(MedicineFilter Filter, bool WithCost)
    {
        public static Request Of(Actor actor, MedicineFilter filter) => new(filter, actor.Can(ReadCosts));
    }

    /// <summary>Lists are written as the import reads them: <c>A &gt; B</c>, <c>Name:Value:Unit;…</c> and <c>INT:</c> before a code of the pharmacy.</summary>
    private const string Sql = $"""
        WITH RECURSIVE paths AS (
            SELECT id, name_en::text AS path FROM catalog.medicine_categories WHERE organization_id = @o AND parent_id IS NULL
            UNION ALL SELECT c.id, p.path || ' > ' || c.name_en FROM catalog.medicine_categories c JOIN paths p ON c.parent_id = p.id WHERE c.organization_id = @o)
        SELECT m.*, paths.path, f.code AS form, t.code AS tax, mf.name_en AS manufacturer, p.pack_price, p.base_unit_price,
            (SELECT string_agg(a.name_en || ':' || trim_scale(i.strength_value) || ':' || i.strength_unit, ';' ORDER BY i.sort_order, a.normalized_name_en) FROM catalog.medicine_ingredients i
                JOIN catalog.active_ingredients a ON a.id = i.active_ingredient_id WHERE i.organization_id = m.organization_id AND i.medicine_id = m.id) AS ingredients,
            (SELECT string_agg(CASE b.format WHEN 'Gtin' THEN b.code ELSE 'INT:' || b.code END, ';' ORDER BY b.is_primary DESC, b.created_at, b.id) FROM catalog.medicine_barcodes b
                WHERE b.organization_id = m.organization_id AND b.medicine_id = m.id) AS barcodes
        FROM catalog.medicines m
        JOIN paths ON paths.id = m.category_id
        JOIN catalog.dosage_forms f ON f.id = m.dosage_form_id
        JOIN catalog.tax_categories t ON t.id = m.tax_category_id
        JOIN catalog.medicine_prices p ON p.organization_id = m.organization_id AND p.medicine_id = m.id
        LEFT JOIN catalog.manufacturers mf ON mf.id = m.manufacturer_id
        """;

    internal const string KindName = "medicines";

    public string Kind => KindName;

    public TimeSpan Lifetime => TimeSpan.FromHours(24);

    public Error? Check(Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return ExportAccess.Require(actor, null, export.Read<Request>().WithCost ? ["catalog.medicines.export", ReadCosts] : ["catalog.medicines.export"]);
    }

    public async Task<Result<ExportedFile>> WriteAsync(Actor actor, FileExport export, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(export);
        return Result<ExportedFile>.Success(new ExportedFile(FileName, ContentType, await WriteAsync(actor, export.Read<Request>(), output, cancellationToken)));
    }

    public Task OnFinishedAsync(DbSession s, Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return AuditAsync(s, actor, export.Read<Request>(), export.RowCount, export.Id, export.Status);
    }

    internal static Task AuditAsync(DbSession s, Actor actor, Request request, long? rows, Guid? exportId, string outcome)
        => s.AuditAsync(actor, "CATALOG.MEDICINES_EXPORTED", "Organization", actor.OrganizationId, after: new
        {
            exportId, outcome, rowCount = rows, request.WithCost,
            filters = JsonSerializer.SerializeToNode(request.Filter, JsonSerializerOptions.Web)!.AsObject().Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value!.ToString()),
        });

    internal async Task<long> WriteAsync(Actor actor, Request request, Stream output, CancellationToken ct)
    {
        var query = MedicineList.Prepare(actor, request.Filter).Value!; // checked when it was asked for
        var columns = ImportFile.AllColumns.Where(c => c != CostColumn || request.WithCost).ToList();
        long rows = 0;
        await using var s = await db.OpenAsync(ct);
        await using var csv = new CsvLines(output);
        await csv.WriteAsync([.. columns]);
        await foreach (var cells in s.StreamAsync($"{Sql}{MedicineList.Where} ORDER BY {query.Order}, m.id", r => columns.ConvertAll(c => Cell(r, c)), query.Parameters))
        {
            await csv.WriteAsync(cells);
            rows++;
        }

        return rows;
    }

    /// <summary>Numbers stay numbers, so that only texts are protected against formulas.</summary>
    private static object? Cell(NpgsqlDataReader r, string column) => column switch
    {
        "code" => r.Get<string>("code"),
        "tradeNameEn" => r.Get<string>("trade_name_en"),
        "tradeNameAr" => r.Get<string>("trade_name_ar"),
        "genericName" => r.Get<string>("generic_name"),
        "category" => r.Get<string>("path"),
        "manufacturer" => r.Get<string>("manufacturer"),
        "dosageForm" => r.Get<string>("form"),
        "strengthText" => r.Get<string>("strength_text"),
        "ingredients" => r.Get<string>("ingredients"),
        "packSize" => r.Get<int>("pack_size"),
        "baseUnitNameEn" => r.Get<string>("base_unit_name_en"),
        "baseUnitNameAr" => r.Get<string>("base_unit_name_ar"),
        "allowSplitPack" => YesNo(r.Get<bool>("allow_split_pack")),
        "prescriptionClass" => r.Get<string>("prescription_class"),
        "taxCategory" => r.Get<string>("tax"),
        "storageCondition" => r.Get<string>("storage_condition"),
        "protectFromLight" => YesNo(r.Get<bool>("protect_from_light")),
        "storageInstructionsEn" => r.Get<string>("storage_instructions_en"),
        "storageInstructionsAr" => r.Get<string>("storage_instructions_ar"),
        "defaultMinStock" => r.Get<int?>("default_min_stock"),
        "barcodes" => r.Get<string>("barcodes"),
        "sellingPrice" => r.Get<decimal>("pack_price"),
        "baseUnitPrice" => r.Get<decimal?>("base_unit_price"),
        CostColumn => r.Get<decimal?>("last_purchase_cost"),
        "descriptionEn" => r.Get<string>("description_en"),
        "descriptionAr" => r.Get<string>("description_ar"),
        "status" => r.Get<string>("status"),
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, "The template has a new column that the export does not know."),
    };

    private static string YesNo(bool value) => value ? "TRUE" : "FALSE";
}

/// <summary>Answers a small file at once and queues a large one. Apart from <see cref="MedicineFile"/>, because <see cref="FileExports"/> itself needs every kind.</summary>
public sealed class MedicineExport(Db db, FileExports exports, IEnumerable<IFileExportKind> kinds)
{
    public const int MaxDirect = 5_000;

    private readonly MedicineFile _writer = kinds.OfType<MedicineFile>().Single();

    /// <param name="format">Only <c>csv</c>, which is the default (D-21).</param>
    public async Task<Result<MedicineExportResult>> ExportAsync(Actor actor, MedicineFilter filter, string? format, CancellationToken ct)
    {
        var wanted = MedicineFile.Request.Of(actor, filter with { Page = null, PageSize = null });
        var query = MedicineList.Prepare(actor, wanted.Filter);
        if (format is not (null or "csv") || !query.IsSuccess)
        {
            return Result<MedicineExportResult>.Failure(query.Error ?? Errors.Validation(("format", "COMMON.INVALID_ENUM")));
        }

        long rows;
        await using (var s = await db.OpenAsync(ct))
        {
            rows = await s.ScalarAsync<long>("SELECT count(*) FROM catalog.medicines m" + MedicineList.Where, query.Value!.Parameters);
        }

        if (rows > MaxDirect)
        {
            var queued = await db.TransactAsync(s => exports.RequestAsync(s, actor, MedicineFile.KindName, null, wanted), ct);
            return queued.IsSuccess ? Result<MedicineExportResult>.Success(new MedicineExportResult(null, queued.Value)) : Result<MedicineExportResult>.Failure(queued.Error!);
        }

        using var file = new MemoryStream();
        var written = await _writer.WriteAsync(actor, wanted, file, ct);
        await db.TransactAsync(async s =>
        {
            await MedicineFile.AuditAsync(s, actor, wanted, written, null, "Completed");
            return Result.Success();
        }, ct);
        return Result<MedicineExportResult>.Success(new MedicineExportResult(file.ToArray(), null));
    }
}
