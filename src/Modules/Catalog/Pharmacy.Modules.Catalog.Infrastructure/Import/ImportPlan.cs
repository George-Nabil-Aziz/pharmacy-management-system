using System.Globalization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

/// <param name="UnitPriceStays">Only for a new pack price: the medicine's own price for one unit, when the file does not give a new one and it stays (SPEC-03 §8.6).</param>
public sealed record FieldChange(string Column, string? From, string? To, string? UnitPriceStays = null);

/// <summary>What a valid row does. <see cref="Current"/> is null for a new medicine.</summary>
internal sealed record PlannedMedicine
{
    public required ImportRow Row { get; init; }
    public required MedicineDetail? Current { get; init; }
    public required MedicineInput Input { get; init; }
    public required string PrescriptionClass { get; init; }
    public required PackPrice Price { get; init; }

    /// <summary>Null when the composition stays.</summary>
    public required IReadOnlyList<IngredientInput>? Ingredients { get; init; }

    public required IReadOnlyList<BarcodeInput> NewBarcodes { get; init; }

    /// <summary>For a new medicine only (SPEC-03 §8.6).</summary>
    public required decimal? Cost { get; init; }
    public required string Status { get; init; }
    public required IReadOnlyList<FieldChange> Changes { get; init; }

    public string Outcome => Current is null ? "Create" : Changes.Count > 0 ? "Update" : "Unchanged";

    public bool UnitPriceStays => Changes.Any(c => c.UnitPriceStays is not null);

    public IEnumerable<Guid> References => new[] { Input.CategoryId, Input.ManufacturerId, Input.DosageFormId }.OfType<Guid>().Concat((Ingredients ?? []).Select(i => i.ActiveIngredientId!.Value));
}

/// <summary>
/// Decides what every row of a file does, with the rules of the medicine form (<see cref="MedicineValidation"/>), and changes nothing.
/// The preview and the import use the same plan, so the import does what the preview said.
/// </summary>
internal sealed class ImportPlan
{
    private static readonly string[] Statuses = ["Active", "Inactive"];

    /// <summary>The fields of the form that a cell sets as it is, for the list of changes.</summary>
    private static readonly (string Column, Func<MedicineInput, object?> Value)[] Fields =
    [
        ("code", m => m.Code), ("tradeNameEn", m => m.TradeNameEn), ("tradeNameAr", m => m.TradeNameAr), ("genericName", m => m.GenericName), ("strengthText", m => m.StrengthText), ("packSize", m => m.PackSize),
        ("baseUnitNameEn", m => m.BaseUnitNameEn), ("baseUnitNameAr", m => m.BaseUnitNameAr), ("allowSplitPack", m => m.AllowSplitPack), ("storageCondition", m => m.StorageCondition),
        ("protectFromLight", m => m.ProtectFromLight), ("storageInstructionsEn", m => m.StorageInstructionsEn), ("storageInstructionsAr", m => m.StorageInstructionsAr),
        ("defaultMinStock", m => m.DefaultMinStock), ("descriptionEn", m => m.DescriptionEn), ("descriptionAr", m => m.DescriptionAr),
    ];

    private readonly DbSession _s;
    private readonly Actor _actor;
    private readonly ImportOptions _options;
    private readonly int _priceThreshold;
    private readonly Dictionary<(string Name, Guid Form, string? Strength), string> _sameName = [];
    private readonly Dictionary<(string Name, Guid Form, string? Strength), int> _sameNameInFile = [];

    private ImportPlan(DbSession s, Actor actor, ImportOptions options, int priceThreshold, IReadOnlyList<ImportRow> rows, ImportReferences references)
        => (_s, _actor, _options, _priceThreshold, Rows, References) = (s, actor, options, priceThreshold, rows, references);

    public IReadOnlyList<ImportRow> Rows { get; }

    public ImportReferences References { get; }

    /// <summary>The medicines of the valid rows, by row.</summary>
    public Dictionary<ImportRow, PlannedMedicine> Medicines { get; } = [];

    /// <summary>The medicines that rows with an error mean, as far as they are known.</summary>
    public Dictionary<ImportRow, MedicineDetail> Matches { get; private set; } = [];

    public static async Task<ImportPlan> MakeAsync(DbSession s, Actor actor, CsvUpload file, ImportOptions options, int priceThreshold, IMedicineStockProbe stock)
    {
        var rows = Enumerable.Range(0, file.Count).Select(i => new ImportRow(file, i)).ToList();
        rows.ForEach(r => r.Read());
        var plan = new ImportPlan(s, actor, options, priceThreshold, rows, await ImportReferences.LoadAsync(s, actor, options.CreateMissingReferenceData));
        plan.RefuseRepeatedKeys();
        await plan.MatchAsync();
        await plan.LoadSameNamesAsync();
        foreach (var row in rows.Where(r => !r.IsUnusable))
        {
            plan.Decide(row, plan.Matches.GetValueOrDefault(row));
        }

        await plan.CheckStockAsync(stock);
        return plan;
    }

    private static string Normalized(string barcode) => Barcode.Normalize(barcode);

    /// <summary>A code or barcode in two rows: one of them would overwrite the other (VR-03-027).</summary>
    private void RefuseRepeatedKeys()
    {
        var seen = new Dictionary<(string Column, string Key), ImportRow>();
        foreach (var row in Rows)
        {
            foreach (var key in row.Barcodes.Select(b => ("barcodes", Normalized(b.Code))).Concat(row.Code is null ? [] : [("code", row.Code)]))
            {
                if (!seen.TryAdd(key, row))
                {
                    RefuseBoth(key.Item1, row, seen[key]);
                }
            }
        }
    }

    private static void RefuseBoth(string column, ImportRow row, ImportRow other)
    {
        row.Refuse(column, "CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE", other.Number);
        other.Refuse(column, "CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE", row.Number);
    }

    /// <summary>
    /// The medicine that a row means: by the key the user chose, or by the other one when that cell is empty. Whatever the row says
    /// about a second medicine is an error (BR-03-019).
    /// </summary>
    private async Task MatchAsync()
    {
        var barcodes = await IdsAsync("SELECT normalized_code, medicine_id FROM catalog.medicine_barcodes WHERE organization_id = @o AND normalized_code = ANY(@keys)", Rows.SelectMany(r => r.Barcodes).Select(b => Normalized(b.Code)));
        var codes = await IdsAsync("SELECT code, id FROM catalog.medicines WHERE organization_id = @o AND code = ANY(@keys)", Rows.Select(r => r.Code).OfType<string>());
        var targets = new Dictionary<ImportRow, Guid>();
        var rowOf = new Dictionary<Guid, ImportRow>();
        foreach (var row in Rows)
        {
            var byBarcode = row.Barcodes.Select(b => barcodes.GetValueOrDefault(Normalized(b.Code))).Where(id => id != Guid.Empty).Distinct().ToList();
            var byCode = row.Code is null ? Guid.Empty : codes.GetValueOrDefault(row.Code);
            var useBarcode = _options.MatchBy == ImportOptions.Barcode ? row.Barcodes.Count > 0 : row.Code is null;
            if (useBarcode && byBarcode.Count > 1)
            {
                row.RefuseAll("barcodes", "CATALOG.IMPORT_AMBIGUOUS_MATCH");
                continue;
            }

            var target = useBarcode ? byBarcode.FirstOrDefault() : byCode;
            row.RefuseIf(byBarcode.Exists(id => id != target), "barcodes", CatalogErrors.BarcodeDuplicate.Code);
            row.RefuseIf(byCode != Guid.Empty && byCode != target, "code", CatalogErrors.CodeDuplicate.Code);
            if (target == Guid.Empty)
            {
                continue;
            }

            targets.Add(row, target);
            if (!rowOf.TryAdd(target, row))
            {
                RefuseBoth(useBarcode ? "barcodes" : "code", row, rowOf[target]);
            }
        }

        var medicines = (await MedicineReader.FindManyAsync(_s, _actor, [.. rowOf.Keys])).ToDictionary(m => m.Id);
        Matches = targets.Where(t => medicines.ContainsKey(t.Value)).ToDictionary(t => t.Key, t => medicines[t.Value]);
    }

    private async Task<Dictionary<string, Guid>> IdsAsync(string sql, IEnumerable<string> keys)
        => (await _s.QueryAsync(sql, r => (Key: r.GetString(0), Id: r.GetGuid(1)), ("o", _actor.OrganizationId), ("keys", keys.Distinct().ToArray()))).ToDictionary(k => k.Key, k => k.Id);

    private async Task LoadSameNamesAsync()
    {
        if (_options.ConfirmDuplicates)
        {
            return;
        }

        var names = Rows.Where(r => !Matches.ContainsKey(r)).Select(r => r["tradeNameEn"].Normalized()).OfType<string>().Distinct().ToArray();
        foreach (var (name, form, strength, code) in await _s.QueryAsync("""
            SELECT normalized_name_en, dosage_form_id, strength_text, code FROM catalog.medicines WHERE organization_id = @o AND normalized_name_en = ANY(@names) AND status = 'Active'
            """, r => (r.GetString(0), r.GetGuid(1), r.Get<string>("strength_text"), r.GetString(3)), ("o", _actor.OrganizationId), ("names", names)))
        {
            _sameName.TryAdd((name, form, strength.Normalized()), code);
        }
    }

    private void Decide(ImportRow row, MedicineDetail? current)
    {
        var basis = current is null ? new MedicineInput { StorageCondition = StorageCondition.RoomTemperature, TaxCategoryId = References.DefaultTaxCategoryId } : InputOf(current);
        var ingredients = Ingredients(row, current);
        var strengths = ingredients is null ? null : MedicineWriter.Strengths(ingredients);
        var input = basis with
        {
            Code = row.Code ?? basis.Code,
            TradeNameEn = row["tradeNameEn"] ?? basis.TradeNameEn,
            TradeNameAr = row["tradeNameAr"] ?? basis.TradeNameAr,
            GenericName = row["genericName"] ?? basis.GenericName,
            CategoryId = Reference(row, "category", current?.CategoryId, References.Category) ?? basis.CategoryId,
            ManufacturerId = Reference(row, "manufacturer", current?.ManufacturerId, References.Manufacturer) ?? basis.ManufacturerId,
            DosageFormId = Reference(row, "dosageForm", current?.DosageFormId, References.DosageForm) ?? basis.DosageFormId,
            TaxCategoryId = Reference(row, "taxCategory", current?.TaxCategoryId, References.TaxCategory) ?? basis.TaxCategoryId,
            StrengthText = row["strengthText"] ?? (strengths is null ? basis.StrengthText : current is null ? Composition.StrengthText(strengths) : Composition.StrengthTextAfterChange(current.StrengthText, MedicineWriter.Strengths(current), strengths)),
            PackSize = row.Whole("packSize") ?? basis.PackSize,
            BaseUnitNameEn = row["baseUnitNameEn"] ?? basis.BaseUnitNameEn,
            BaseUnitNameAr = row["baseUnitNameAr"] ?? basis.BaseUnitNameAr,
            AllowSplitPack = row.YesNo("allowSplitPack") ?? basis.AllowSplitPack,
            DescriptionEn = row["descriptionEn"] ?? basis.DescriptionEn,
            DescriptionAr = row["descriptionAr"] ?? basis.DescriptionAr,
            DefaultMinStock = row.Whole("defaultMinStock") ?? basis.DefaultMinStock,
            StorageCondition = row.OneOf("storageCondition", StorageCondition.All) ?? basis.StorageCondition,
            ProtectFromLight = row.YesNo("protectFromLight") ?? basis.ProtectFromLight,
            StorageInstructionsEn = row["storageInstructionsEn"] ?? basis.StorageInstructionsEn,
            StorageInstructionsAr = row["storageInstructionsAr"] ?? basis.StorageInstructionsAr,
        };
        var errors = new FieldErrors();
        errors.Medicine(input);
        errors.Ingredients(ingredients ?? []);
        var medicine = new PlannedMedicine
        {
            Row = row,
            Current = current,
            Input = input,
            PrescriptionClass = Class(row, current),
            Price = Price(row, current, input.AllowSplitPack, errors),
            Ingredients = ingredients,
            NewBarcodes = NewBarcodes(row, current),
            Cost = Cost(row),
            Status = Status(row, current),
            Changes = [],
        };
        foreach (var (field, code) in errors.All)
        {
            row.Refuse(Column(field), code);
        }

        if (current is null)
        {
            RefusePossibleDuplicate(row, input);
        }

        if (row.IsValid)
        {
            Medicines.Add(row, current is null ? medicine : medicine with { Changes = Changes(medicine, current) });
        }
    }

    private static MedicineInput InputOf(MedicineDetail m) => new()
    {
        Code = m.Code, TradeNameEn = m.TradeNameEn, TradeNameAr = m.TradeNameAr, GenericName = m.GenericName, CategoryId = m.CategoryId, ManufacturerId = m.ManufacturerId, DosageFormId = m.DosageFormId,
        TaxCategoryId = m.TaxCategoryId, StrengthText = m.StrengthText, PackSize = m.PackSize, BaseUnitNameEn = m.BaseUnitNameEn, BaseUnitNameAr = m.BaseUnitNameAr, AllowSplitPack = m.AllowSplitPack,
        PackDescription = m.PackDescription, DescriptionEn = m.DescriptionEn, DescriptionAr = m.DescriptionAr, DefaultMinStock = m.DefaultMinStock, StorageCondition = m.StorageCondition,
        ProtectFromLight = m.ProtectFromLight, StorageInstructionsEn = m.StorageInstructionsEn, StorageInstructionsAr = m.StorageInstructionsAr,
    };

    /// <summary>The column of a field of the form.</summary>
    private static string Column(string field) => field switch
    {
        "categoryId" => "category",
        "dosageFormId" => "dosageForm",
        "price.packPrice" => "sellingPrice",
        "price.baseUnitPrice" => "baseUnitPrice",
        _ when field.StartsWith("ingredients", StringComparison.Ordinal) => "ingredients",
        _ => field,
    };

    private static Guid? Reference(ImportRow row, string column, Guid? current, Func<string, (Guid? Id, string? Error)> find)
    {
        if (row[column] is not { } name)
        {
            return null;
        }

        var (id, error) = find(name);
        if (error is not null && (id is null || id != current))
        {
            row.Refuse(column, error);
        }

        return id;
    }

    /// <summary>The composition in the file; null when the cell is empty or says what is stored.</summary>
    private List<IngredientInput>? Ingredients(ImportRow row, MedicineDetail? current)
    {
        if (row["ingredients"] is not { } cell)
        {
            return null;
        }

        if (ImportCell.Ingredients(cell) is not { } parsed)
        {
            row.Refuse("ingredients", ImportCell.IngredientsInvalid);
            return null;
        }

        var rows = new List<IngredientInput>();
        foreach (var (name, strength) in parsed)
        {
            var (id, error) = References.Ingredient(name);
            if (error is not null && current?.Ingredients.Any(i => i.ActiveIngredientId == id) != true)
            {
                row.Refuse("ingredients", error);
                return null;
            }

            rows.Add(new IngredientInput(id, strength.Value, strength.Unit, null));
        }

        return current is not null && rows.Select(r => (r.ActiveIngredientId!.Value, r.StrengthValue!.Value, r.StrengthUnit!)).SequenceEqual(current.Ingredients.Select(i => (i.ActiveIngredientId, i.StrengthValue, i.StrengthUnit)))
            ? null : rows;
    }

    private string Class(ImportRow row, MedicineDetail? current)
    {
        var stored = current?.PrescriptionClass ?? PrescriptionClass.PrescriptionOnly;
        var wanted = row.OneOf("prescriptionClass", PrescriptionClass.All) ?? stored;
        RefuseWithout("catalog.medicines.classify", wanted != stored, row, "prescriptionClass");
        return wanted;
    }

    private PackPrice Price(ImportRow row, MedicineDetail? current, bool allowSplitPack, FieldErrors errors)
    {
        foreach (var column in new[] { "sellingPrice", "baseUnitPrice" })
        {
            // As on the page of the medicine, the price of the organization is for users of all branches (SPEC-03 §11.4).
            row.RefuseIf(row[column] is not null && !(_actor.Can("catalog.prices.update") && _actor.AllBranches), column, NotPermitted);
        }

        var (pack, unit) = (row.Decimal("sellingPrice") ?? current?.Price.PackPrice, row.Decimal("baseUnitPrice"));
        if (pack is null)
        {
            errors.Add("price.packPrice", "COMMON.REQUIRED");
            return new PackPrice(0, null);
        }

        var price = new PackPrice(pack.Value, unit ?? (allowSplitPack ? current?.Price.BaseUnitPrice : null));
        errors.Price(price, allowSplitPack, "price.");
        if (current is not null && !_options.ConfirmLargePriceChanges && price.IsPackPriceValid && price.IsLargeChangeFrom(current.Price.PackPrice, _priceThreshold))
        {
            errors.Add("price.packPrice", CatalogErrors.PriceChangeConfirmationRequired.Code);
        }

        return price;
    }

    private decimal? Cost(ImportRow row)
    {
        RefuseWithout("catalog.costs.read", row["lastPurchaseCost"] is not null, row, "lastPurchaseCost");
        var cost = row.Decimal("lastPurchaseCost");
        row.RefuseIf(cost is { } value && !new PackPrice(value, null).IsPackPriceValid, "lastPurchaseCost", "CATALOG.PRICE_INVALID");
        return cost;
    }

    private string Status(ImportRow row, MedicineDetail? current)
    {
        var stored = current?.Status ?? "Active";
        var wanted = row.OneOf("status", Statuses) ?? stored;
        RefuseWithout("catalog.medicines.deactivate", wanted != stored, row, "status");
        return wanted;
    }

    private const string NotPermitted = "CATALOG.IMPORT_COLUMN_NOT_PERMITTED";

    private void RefuseWithout(string permission, bool used, ImportRow row, string column) => row.RefuseIf(used && !_actor.Can(permission), column, NotPermitted);

    /// <summary>The barcodes that the medicine does not have yet; an import never removes one.</summary>
    private static List<BarcodeInput> NewBarcodes(ImportRow row, MedicineDetail? current)
    {
        var known = current?.Barcodes.Select(b => b.NormalizedCode).ToHashSet() ?? [];
        var added = row.Barcodes.Where(b => known.Add(Normalized(b.Code))).Select(b => new BarcodeInput(b.Code, b.Format)).ToList();
        row.RefuseIf(added.Count > 0 && known.Count > Barcode.MaxPerMedicine, "barcodes", CatalogErrors.BarcodeLimitExceeded.Code);
        return added;
    }

    /// <summary>FR-03-012, also for two new medicines in one file.</summary>
    private void RefusePossibleDuplicate(ImportRow row, MedicineInput input)
    {
        if (_options.ConfirmDuplicates || input.TradeNameEn.Normalized() is not { } name || input.DosageFormId is not { } form)
        {
            return;
        }

        var key = (name, form, input.StrengthText.Normalized());
        if (_sameName.TryGetValue(key, out var medicine))
        {
            row.Refuse("tradeNameEn", CatalogErrors.PossibleDuplicate.Code, medicine: medicine);
        }
        else if (!_sameNameInFile.TryAdd(key, row.Number))
        {
            row.Refuse("tradeNameEn", CatalogErrors.PossibleDuplicate.Code, _sameNameInFile[key]);
        }
    }

    private static List<FieldChange> Changes(PlannedMedicine medicine, MedicineDetail current)
    {
        var (row, before, after) = (medicine.Row, InputOf(current), medicine.Input);
        var changes = Fields.Where(f => !Equals(f.Value(before), f.Value(after))).Select(f => new FieldChange(f.Column, Text(f.Value(before)), Text(f.Value(after)))).ToList();
        void Add(bool changed, string column, object? from, object? to, object? unitPriceStays = null)
        {
            if (changed)
            {
                changes.Add(new FieldChange(column, Text(from), Text(to), Text(unitPriceStays)));
            }
        }

        Add(before.CategoryId != after.CategoryId, "category", current.Category.En, row["category"]);
        Add(before.ManufacturerId != after.ManufacturerId, "manufacturer", current.Manufacturer?.En, row["manufacturer"]);
        Add(before.DosageFormId != after.DosageFormId, "dosageForm", current.DosageForm.En, row["dosageForm"]);
        Add(before.TaxCategoryId != after.TaxCategoryId, "taxCategory", current.TaxCategory.En, row["taxCategory"]);
        Add(medicine.Ingredients is not null, "ingredients", string.Join(';', current.Ingredients.Select(i => $"{i.NameEn}:{Text(i.StrengthValue)}:{i.StrengthUnit}")), row["ingredients"]);
        Add(medicine.PrescriptionClass != current.PrescriptionClass, "prescriptionClass", current.PrescriptionClass, medicine.PrescriptionClass);
        Add(medicine.NewBarcodes.Count > 0, "barcodes", null, string.Join(';', medicine.NewBarcodes.Select(b => b.Code)));
        Add(medicine.Price.Pack != current.Price.PackPrice, "sellingPrice", current.Price.PackPrice, medicine.Price.Pack, row["baseUnitPrice"] is null ? medicine.Price.BaseUnit : null);
        Add(medicine.Price.BaseUnit != current.Price.BaseUnitPrice, "baseUnitPrice", current.Price.BaseUnitPrice, medicine.Price.BaseUnit);
        Add(medicine.Status != current.Status, "status", current.Status, medicine.Status);
        return changes;
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        decimal number => number.ToString("0.####", CultureInfo.InvariantCulture),
        bool yes => yes ? "TRUE" : "FALSE",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The pack size is fixed and the medicine stays active while there is stock (BR-03-006, FR-03-026). The medicine is locked first, as
    /// a receipt or sale does, so its stock cannot appear in the meantime. An import locks all medicines that it changes here, because
    /// locking the rest of them later could wait for a receipt that waits for these.
    /// </summary>
    private async Task CheckStockAsync(IMedicineStockProbe stock)
    {
        var affected = Medicines.Values.Where(m => m.Current is not null && (m.Input.PackSize != m.Current.PackSize || (m.Status != m.Current.Status && m.Status == "Inactive"))).ToList();
        if (affected.Count == 0)
        {
            return;
        }

        var locked = _options.DryRun ? affected : Medicines.Values.Where(m => m.Outcome == "Update");
        await _s.ExecuteAsync("SELECT 1 FROM catalog.medicines WHERE organization_id = @o AND id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE", ("o", _actor.OrganizationId), ("ids", locked.Select(m => m.Current!.Id).ToArray()));
        foreach (var medicine in affected)
        {
            var found = await stock.GetStockAsync(_s.Transaction!, _actor.OrganizationId, medicine.Current!.Id, _s.Ct);
            medicine.Row.RefuseIf(medicine.Input.PackSize != medicine.Current.PackSize && (found.OnHand > 0 || found.Reserved > 0), "packSize", CatalogErrors.PackSizeChangeBlocked.Code);
            medicine.Row.RefuseIf(medicine.Status == "Inactive" && medicine.Current.Status == "Active" && found.OnHand > 0, "status", CatalogErrors.MedicineHasStock.Code);
            if (!medicine.Row.IsValid)
            {
                Medicines.Remove(medicine.Row);
            }
        }
    }
}
