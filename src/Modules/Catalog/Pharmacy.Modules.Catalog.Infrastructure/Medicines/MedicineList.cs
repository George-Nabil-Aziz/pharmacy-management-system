using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Query values of the medicine list (FR-03-030). <c>Sort</c> is a comma list such as <c>-updatedAt,code</c>.</summary>
public sealed record MedicineFilter(
    string? Status, Guid? CategoryId, Guid? ManufacturerId, Guid? DosageFormId, string? PrescriptionClass, Guid? ActiveIngredientId, string? StorageCondition, Guid? TaxCategoryId,
    bool? HasBarcode, string? Sort, int? Page, int? PageSize);

/// <summary>Filtered, sorted and paged medicines with organization prices (US-03-12).</summary>
public sealed class MedicineList(Db db)
{
    private static readonly Dictionary<string, string> SortColumns = new(StringComparer.Ordinal)
    {
        ["tradeNameEn"] = "m.normalized_name_en",
        ["tradeNameAr"] = "m.normalized_name_ar",
        ["code"] = "m.code",
        ["createdAt"] = "m.created_at",
        ["updatedAt"] = "COALESCE(m.updated_at, m.created_at)",
    };

    /// <summary>A category filter includes every descendant category.</summary>
    internal const string InCategory = """
        (@category::uuid IS NULL OR m.category_id IN (
               WITH RECURSIVE tree AS (
                   SELECT id FROM catalog.medicine_categories WHERE organization_id = @o AND id = @category
                   UNION SELECT c.id FROM catalog.medicine_categories c JOIN tree ON c.parent_id = tree.id WHERE c.organization_id = @o)
               SELECT id FROM tree))
        """;

    internal const string Where = $"""
         WHERE m.organization_id = @o
           AND (@status::text IS NULL OR m.status = @status)
           AND {InCategory}
           AND (@manufacturer::uuid IS NULL OR m.manufacturer_id = @manufacturer)
           AND (@form::uuid IS NULL OR m.dosage_form_id = @form)
           AND (@class::text IS NULL OR m.prescription_class = @class)
           AND (@storage::text IS NULL OR m.storage_condition = @storage)
           AND (@tax::uuid IS NULL OR m.tax_category_id = @tax)
           AND (@ingredient::uuid IS NULL OR EXISTS (SELECT 1 FROM catalog.medicine_ingredients i WHERE i.organization_id = @o AND i.medicine_id = m.id AND i.active_ingredient_id = @ingredient))
           AND (@hasBarcode::boolean IS NULL OR @hasBarcode = EXISTS (SELECT 1 FROM catalog.medicine_barcodes b WHERE b.organization_id = @o AND b.medicine_id = m.id))
        """;

    /// <summary>The values of <see cref="Where"/> and the order, or what is wrong with the filter.</summary>
    internal static Result<Query> Prepare(Actor actor, MedicineFilter filter)
    {
        var errors = new FieldErrors();
        errors.OneOf("status", filter.Status, ["Active", "Inactive"]);
        errors.OneOf("prescriptionClass", filter.PrescriptionClass, PrescriptionClass.All);
        errors.OneOf("storageCondition", filter.StorageCondition, StorageCondition.All);
        var sort = (filter.Sort.Clean() ?? "tradeNameEn").Split(',').Select(f => (Field: f.TrimStart('-'), Descending: f.StartsWith('-'))).ToList();
        errors.AddIf(sort.Any(f => !SortColumns.ContainsKey(f.Field)), "sort", "COMMON.INVALID_ENUM");
        if (errors.ToError() is { } invalid)
        {
            return Result<Query>.Failure(invalid);
        }

        return Result<Query>.Success(new Query(
        [
            ("o", actor.OrganizationId), ("status", filter.Status.Clean()), ("category", filter.CategoryId), ("manufacturer", filter.ManufacturerId), ("form", filter.DosageFormId),
            ("class", filter.PrescriptionClass.Clean()), ("ingredient", filter.ActiveIngredientId), ("storage", filter.StorageCondition.Clean()), ("tax", filter.TaxCategoryId),
            ("hasBarcode", filter.HasBarcode),
        ], string.Join(", ", sort.Select(f => $"{SortColumns[f.Field]}{(f.Descending ? " DESC" : "")} NULLS LAST"))));
    }

    internal sealed record Query((string Name, object? Value)[] Parameters, string Order);

    public async Task<Result<Page<MedicineListItem>>> ListAsync(Actor actor, MedicineFilter filter, CancellationToken ct)
    {
        var (query, paging) = (Prepare(actor, filter), Paging.From(filter.Page, filter.PageSize));
        if ((query.Error ?? paging.Error) is { } invalid)
        {
            return Result<Page<MedicineListItem>>.Failure(invalid);
        }

        var (parameters, order) = query.Value!;
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM catalog.medicines m" + Where, parameters);
        var items = await s.QueryAsync($"SELECT {MedicineListItem.Columns} FROM catalog.medicines m {MedicineListItem.Joins}{Where} ORDER BY {order}, m.id LIMIT @limit OFFSET @offset",
            MedicineListItem.Map, [.. parameters, ("b", null), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset)]);
        return Result<Page<MedicineListItem>>.Success(new Page<MedicineListItem>(items, paging.Value.Number, paging.Value.Size, total));
    }
}
