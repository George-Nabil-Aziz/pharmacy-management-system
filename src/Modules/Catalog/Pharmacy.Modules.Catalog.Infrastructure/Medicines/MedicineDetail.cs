using System.Text.Json.Serialization;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

public sealed record LocalizedName(string En, string? Ar);

public sealed record MedicineIngredient(Guid ActiveIngredientId, string NameEn, string? NameAr, decimal StrengthValue, string StrengthUnit, int SortOrder);

/// <param name="BaseUnitPrice">The explicit unit price, if one is set.</param>
/// <param name="EffectiveBaseUnitPrice">The price one base unit is sold for; null when the pack may not be split.</param>
public sealed record MedicinePrice(decimal PackPrice, decimal? BaseUnitPrice, decimal? EffectiveBaseUnitPrice);

public sealed record BranchPrice(Guid BranchId, decimal PackPrice, decimal? BaseUnitPrice, decimal? EffectiveBaseUnitPrice);

/// <summary>Everything a user may see about one medicine (US-03-12-AC2).</summary>
public sealed record MedicineDetail
{
    public required Guid Id { get; init; }
    public required string Code { get; init; }
    public required string TradeNameEn { get; init; }
    public string? TradeNameAr { get; init; }
    public string? GenericName { get; init; }
    public required Guid CategoryId { get; init; }
    public required LocalizedName Category { get; init; }
    public Guid? ManufacturerId { get; init; }
    public LocalizedName? Manufacturer { get; init; }
    public required Guid DosageFormId { get; init; }
    public required LocalizedName DosageForm { get; init; }
    public required Guid TaxCategoryId { get; init; }
    public required LocalizedName TaxCategory { get; init; }
    public required decimal TaxRatePercent { get; init; }
    public string? StrengthText { get; init; }
    public required IReadOnlyList<MedicineIngredient> Ingredients { get; init; }
    public required IReadOnlyList<MedicineBarcode> Barcodes { get; init; }
    /// <summary>Linked alternatives, inactive ones included.</summary>
    public required int AlternativesCount { get; init; }
    public required int PackSize { get; init; }
    public required string BaseUnitNameEn { get; init; }
    public string? BaseUnitNameAr { get; init; }
    public required bool AllowSplitPack { get; init; }
    public string? PackDescription { get; init; }
    public string? DescriptionEn { get; init; }
    public string? DescriptionAr { get; init; }
    public required string PrescriptionClass { get; init; }
    public int? DefaultMinStock { get; init; }
    public required string StorageCondition { get; init; }
    public required bool IsRefrigerated { get; init; }
    public required bool ProtectFromLight { get; init; }
    public string? StorageInstructionsEn { get; init; }
    public string? StorageInstructionsAr { get; init; }
    public required MedicinePrice Price { get; init; }

    /// <summary>Overrides of the branches the user can access.</summary>
    public required IReadOnlyList<BranchPrice> BranchPrices { get; init; }

    /// <summary>Per base unit. Left out of the response without <c>catalog.costs.read</c> (BR-03-021), and when no cost is known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LastPurchaseCost { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastPurchaseCostAt { get; init; }

    public required string Status { get; init; }
    public DateTimeOffset? DeactivatedAt { get; init; }
    public string? DeactivationReason { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>One ETag covers the medicine with its composition, prices and status.</summary>
    public required string Etag { get; init; }
}
