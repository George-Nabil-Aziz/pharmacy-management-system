using System.Text.RegularExpressions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

/// <param name="Kind"><c>category</c>, <c>manufacturer</c>, <c>ingredient</c> or <c>dosageForm</c>.</param>
/// <param name="Name">The whole path of a category.</param>
public sealed record NewReference(string Kind, string Name);

/// <summary>
/// Finds the categories, manufacturers, ingredients, dosage forms and tax categories that a file names (FR-03-036), and adds the missing
/// ones when the user asked for it. A tax category is never added: it needs a rate, which only the accountant knows.
/// </summary>
internal sealed partial class ImportReferences
{
    private const string Categories = "catalog.medicine_categories";

    private readonly bool _createMissing;
    private readonly Dictionary<(string Table, Guid? Parent, string Name), (Guid Id, bool IsActive)> _known = [];
    private readonly Dictionary<Guid, Pending> _pending = [];
    private readonly HashSet<(string Table, string Name)> _ambiguous = [];

    private ImportReferences(bool createMissing) => _createMissing = createMissing;

    private sealed record Pending(Guid Id, string Table, string Name, Guid? ParentId, int Level, string Path, string? Code);

    public Guid DefaultTaxCategoryId { get; private set; }

    [GeneratedRegex(@"\p{IsArabic}")]
    private static partial Regex Arabic();

    [GeneratedRegex("^[A-Z_]{2,30}$")]
    private static partial Regex DosageFormCode();

    /// <param name="createMissing">Also keeps others from changing the categories until the transaction ends.</param>
    public static async Task<ImportReferences> LoadAsync(DbSession s, Actor actor, bool createMissing)
    {
        var references = new ImportReferences(createMissing);
        foreach (var category in (createMissing ? await CategoryService.LockAsync(s, actor) : await CategoryService.LoadAsync(s, actor)).OrderBy(c => c.IsActive))
        {
            references.Know(Categories, category.ParentId, category.NameAr, category.Id, category.IsActive);
            references.Know(Categories, category.ParentId, category.NameEn, category.Id, category.IsActive);
        }

        foreach (var (table, code) in new[] { ("catalog.manufacturers", "NULL::text"), ("catalog.active_ingredients", "NULL::text"), ("catalog.dosage_forms", "code"), ("catalog.tax_categories", "code") })
        {
            // The active one wins when an inactive one has the same name.
            var items = await s.QueryAsync($"SELECT id, name_en, name_ar, {code} AS code, is_active FROM {table} WHERE organization_id = @o ORDER BY is_active, id",
                r => (Id: r.GetGuid(0), En: r.GetString(1), Ar: r.Get<string>("name_ar"), Code: r.Get<string>("code"), Active: r.GetBoolean(4)), ("o", actor.OrganizationId));
            foreach (var item in items)
            {
                references.Know(table, null, item.Ar, item.Id, item.Active);
                references.Know(table, null, item.En, item.Id, item.Active);
            }

            foreach (var item in items)
            {
                references.KnowCode(table, item.Code, item.Id, item.Active);
            }
        }

        references.DefaultTaxCategoryId = await s.ScalarAsync<Guid>("SELECT id FROM catalog.tax_categories WHERE organization_id = @o AND is_default", ("o", actor.OrganizationId));
        return references;
    }

    // Each of these returns the id also with REFERENCE_DATA_INACTIVE: a medicine that already has this entry may keep it (BR-03-014).

    public (Guid? Id, string? Error) Manufacturer(string name) => Find("catalog.manufacturers", null, name, 150);

    public (Guid? Id, string? Error) Ingredient(string name) => Find("catalog.active_ingredients", null, name, 200);

    public (Guid? Id, string? Error) DosageForm(string name)
    {
        var code = TextNormalizer.Normalize(name).Replace(' ', '_').ToUpperInvariant();
        return Find("catalog.dosage_forms", null, name, 100, DosageFormCode().IsMatch(code) ? code : null);
    }

    public (Guid? Id, string? Error) TaxCategory(string name) => Find("catalog.tax_categories", null, name, 0);

    /// <summary><c>Medicines &gt; Painkillers</c>: the names from the top of the tree to the category.</summary>
    public (Guid? Id, string? Error) Category(string path)
    {
        (Guid? id, string? inactive) = (null, null);
        var names = path.Split('>', '›').Select(n => n.Trim()).ToList();
        for (var level = 1; level <= names.Count; level++)
        {
            if (level > CategoryTree.MaxDepth)
            {
                return (null, CatalogErrors.CategoryTooDeep.Code);
            }

            (id, var error) = Find(Categories, id, names[level - 1], 100, level: level, path: string.Join(" > ", names.Take(level)));
            if (id is null)
            {
                return (null, error);
            }

            inactive ??= error;
        }

        return (id, inactive);
    }

    /// <summary>The missing names among these, in the order in which they must be added.</summary>
    public IReadOnlyList<NewReference> New(IEnumerable<Guid> used)
        => [.. Needed(used).Select(p => new NewReference(p.Table switch { Categories => "category", "catalog.manufacturers" => "manufacturer", "catalog.dosage_forms" => "dosageForm", _ => "ingredient" }, p.Path))];

    public Task AddAsync(DbSession s, Actor actor, IEnumerable<Guid> used) => s.ExecuteManyAsync(Needed(used).Select(p =>
    {
        var (columns, values) = p.Table == Categories ? (", parent_id, level", ", @parent, @level") : p.Code is null ? ("", "") : (", code", ", @code");
        var arabic = Arabic().IsMatch(p.Name) ? p.Name : null; // the English name is required, so an Arabic one is both
        return new SqlStatement($"""
            INSERT INTO {p.Table} (id, organization_id, name_en, name_ar, normalized_name_en, normalized_name_ar, created_by{columns})
            VALUES (@id, @o, @en, @ar, @nen, @nar, @u{values})
            """, ("id", p.Id), ("o", actor.OrganizationId), ("en", p.Name), ("ar", arabic), ("nen", p.Name.Normalized()), ("nar", arabic.Normalized()), ("u", actor.UserId),
            ("parent", p.ParentId), ("level", (short)p.Level), ("code", p.Code));
    }));

    private List<Pending> Needed(IEnumerable<Guid> used)
    {
        var needed = new HashSet<Guid>();
        foreach (var id in used)
        {
            for (Guid? next = id; next is { } current && _pending.TryGetValue(current, out var pending) && needed.Add(current); next = pending.ParentId)
            {
            }
        }

        return [.. _pending.Values.Where(p => needed.Contains(p.Id)).OrderBy(p => p.Level)];
    }

    private (Guid? Id, string? Error) Find(string table, Guid? parent, string name, int maxLength, string? code = null, int level = 0, string? path = null)
    {
        if (name.Normalized() is not { } key)
        {
            return (null, CatalogErrors.ReferenceNotFound.Code);
        }

        if (_ambiguous.Contains((table, key)))
        {
            return (null, "CATALOG.IMPORT_REFERENCE_AMBIGUOUS");
        }

        if (_known.TryGetValue((table, parent, key), out var known))
        {
            return (known.Id, known.IsActive ? null : CatalogErrors.ReferenceInactive.Code);
        }

        if (!_createMissing || maxLength == 0 || (table == "catalog.dosage_forms" && code is null))
        {
            return (null, CatalogErrors.ReferenceNotFound.Code);
        }

        if (name.Length > maxLength)
        {
            return (null, "COMMON.MAX_LENGTH");
        }

        var pending = new Pending(Guid.CreateVersion7(), table, name, parent, level, path ?? name, code);
        _pending.Add(pending.Id, pending);
        _known[(table, parent, key)] = (pending.Id, true);
        return (pending.Id, null);
    }

    private void Know(string table, Guid? parent, string? name, Guid id, bool isActive)
    {
        if (name.Normalized() is { } key)
        {
            // Only dosage forms and tax categories may share a name, and their codes tell them apart.
            if (isActive && table is "catalog.dosage_forms" or "catalog.tax_categories" && _known.TryGetValue((table, parent, key), out var other) && other.IsActive && other.Id != id)
            {
                _ambiguous.Add((table, key));
            }

            _known[(table, parent, key)] = (id, isActive);
        }
    }

    /// <summary>A code is unique, so it means its own entry also when another one has it as a name. An inactive entry does not take a name away.</summary>
    private void KnowCode(string table, string? code, Guid id, bool isActive)
    {
        if (code.Normalized() is { } key && (isActive || !(_known.TryGetValue((table, null, key), out var named) && named.IsActive)))
        {
            _known[(table, null, key)] = (id, isActive);
            _ambiguous.Remove((table, key));
        }
    }
}
