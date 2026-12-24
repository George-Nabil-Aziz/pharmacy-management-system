using System.Text.RegularExpressions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

public sealed record IngredientInput(Guid? ActiveIngredientId, decimal? StrengthValue, string? StrengthUnit, int? SortOrder);

public sealed record PriceInput(decimal? PackPrice, decimal? BaseUnitPrice)
{
    public PackPrice ToPrice() => new(PackPrice ?? 0, BaseUnitPrice);
}

/// <summary>Attributes of a medicine that are created and updated together (SPEC-03 §8.2).</summary>
public record MedicineInput
{
    /// <summary>Generated when empty at creation; unchanged when empty in an update.</summary>
    public string? Code { get; init; }
    public string? TradeNameEn { get; init; }
    public string? TradeNameAr { get; init; }
    public string? GenericName { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? ManufacturerId { get; init; }
    public Guid? DosageFormId { get; init; }

    /// <summary>The default tax category when empty at creation; unchanged when empty in an update.</summary>
    public Guid? TaxCategoryId { get; init; }

    /// <summary>Composed from the ingredients when empty.</summary>
    public string? StrengthText { get; init; }
    public int? PackSize { get; init; }
    public string? BaseUnitNameEn { get; init; }
    public string? BaseUnitNameAr { get; init; }
    public bool AllowSplitPack { get; init; }
    public string? PackDescription { get; init; }
    public string? DescriptionEn { get; init; }
    public string? DescriptionAr { get; init; }

    /// <summary><c>PrescriptionOnly</c> when empty. An update may only repeat the stored value (US-03-09-AC3).</summary>
    public string? PrescriptionClass { get; init; }
    public int? DefaultMinStock { get; init; }
    public string? StorageCondition { get; init; }
    public bool ProtectFromLight { get; init; }
    public string? StorageInstructionsEn { get; init; }
    public string? StorageInstructionsAr { get; init; }
}

public sealed record NewMedicineInput : MedicineInput
{
    public IReadOnlyList<IngredientInput>? Ingredients { get; init; }
    public PriceInput? Price { get; init; }

    /// <summary>The first one becomes the primary barcode.</summary>
    public IReadOnlyList<BarcodeInput>? Barcodes { get; init; }

    /// <summary>Creates the medicine although an active one has the same name, dosage form and strength.</summary>
    public bool ConfirmDuplicate { get; init; }
}

/// <summary>Field rules VR-03-001 … VR-03-011, VR-03-016, VR-03-017.</summary>
internal static partial class MedicineValidation
{
    [GeneratedRegex("^[A-Z0-9-]{1,20}$")]
    private static partial Regex CodePattern();

    public static void Medicine(this FieldErrors errors, MedicineInput input)
    {
        errors.AddIf(CodeOf(input) is { } code && !CodePattern().IsMatch(code), "code", "CATALOG.CODE_INVALID");
        errors.Text("tradeNameEn", input.TradeNameEn, 200);
        errors.AddIf(input.TradeNameEn.Normalized() is null, "tradeNameEn", "COMMON.REQUIRED");
        errors.Text("tradeNameAr", input.TradeNameAr, 200);
        errors.Text("genericName", input.GenericName, 300);
        errors.AddIf(input.CategoryId is null, "categoryId", "COMMON.REQUIRED");
        errors.AddIf(input.DosageFormId is null, "dosageFormId", "COMMON.REQUIRED");
        errors.Text("strengthText", input.StrengthText, 100);
        errors.AddIf(input.PackSize is null, "packSize", "COMMON.REQUIRED");
        errors.AddIf(input.PackSize is < 1 or > 10_000, "packSize", "COMMON.OUT_OF_RANGE");
        errors.Text("baseUnitNameEn", input.BaseUnitNameEn, 30, required: true);
        errors.Text("baseUnitNameAr", input.BaseUnitNameAr, 30);
        errors.Text("packDescription", input.PackDescription, 100);
        errors.Text("descriptionEn", input.DescriptionEn, 2000);
        errors.Text("descriptionAr", input.DescriptionAr, 2000);
        errors.OneOf("prescriptionClass", input.PrescriptionClass, PrescriptionClass.All);
        errors.AddIf(input.DefaultMinStock is < 0 or > 1_000_000, "defaultMinStock", "COMMON.OUT_OF_RANGE");
        errors.OneOf("storageCondition", input.StorageCondition, StorageCondition.All);
        errors.Text("storageInstructionsEn", input.StorageInstructionsEn, 500);
        errors.Text("storageInstructionsAr", input.StorageInstructionsAr, 500);
    }

    public static void Ingredients(this FieldErrors errors, IReadOnlyList<IngredientInput> rows)
    {
        errors.AddIf(rows.Count > Composition.MaxIngredients, "ingredients", "CATALOG.INGREDIENT_LIMIT_EXCEEDED");
        errors.AddIf(rows.Where(r => r.ActiveIngredientId is not null).GroupBy(r => r.ActiveIngredientId).Any(g => g.Count() > 1), "ingredients", "CATALOG.INGREDIENT_DUPLICATE");
        for (var i = 0; i < rows.Count; i++)
        {
            errors.AddIf(rows[i].ActiveIngredientId is null, $"ingredients[{i}].activeIngredientId", "COMMON.REQUIRED");
            errors.AddIf(!Composition.IsValidStrength(rows[i].StrengthValue ?? 0), $"ingredients[{i}].strengthValue", "COMMON.OUT_OF_RANGE");
            errors.AddIf(!Composition.StrengthUnits.Contains(rows[i].StrengthUnit), $"ingredients[{i}].strengthUnit", "COMMON.INVALID_ENUM");
        }
    }

    public static void Barcode(this FieldErrors errors, BarcodeInput input, string prefix = "")
    {
        var knownFormat = Domain.Barcode.Formats.Contains(input.Format);
        errors.AddIf(!knownFormat, prefix + "format", "COMMON.INVALID_ENUM");
        if (knownFormat && Domain.Barcode.Validate(Domain.Barcode.Clean(input.Code), input.Format!) is { } code)
        {
            errors.Add(prefix + "code", code);
        }
    }

    public static void Price(this FieldErrors errors, PackPrice price, bool allowSplitPack, string prefix = "")
    {
        errors.AddIf(!price.IsPackPriceValid, prefix + "packPrice", "CATALOG.PRICE_INVALID");
        errors.AddIf(!price.IsBaseUnitPriceValid(allowSplitPack), prefix + "baseUnitPrice", "CATALOG.PRICE_INVALID");
    }

    public static string? CodeOf(MedicineInput input) => input.Code.Clean()?.ToUpperInvariant();
}
