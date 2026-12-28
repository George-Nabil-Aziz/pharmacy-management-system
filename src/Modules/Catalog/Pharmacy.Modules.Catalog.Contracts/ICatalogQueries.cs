using System.Data.Common;
using System.Text.Json.Serialization;

namespace Pharmacy.Modules.Catalog.Contracts;

public sealed record CatalogIngredient(Guid Id, string NameEn, string? NameAr, decimal StrengthValue, string StrengthUnit);

/// <summary>What other modules need to know about a medicine, with the price for one branch (US-03-19).</summary>
public sealed record CatalogMedicine
{
    public required Guid Id { get; init; }
    public required string Code { get; init; }
    public required string TradeNameEn { get; init; }
    public string? TradeNameAr { get; init; }
    public string? StrengthText { get; init; }
    public required Guid CategoryId { get; init; }
    public required string CategoryNameEn { get; init; }
    public string? CategoryNameAr { get; init; }
    public required string DosageFormNameEn { get; init; }
    public string? DosageFormNameAr { get; init; }

    /// <summary>An inactive medicine may not enter a new sale, order, receipt or dispensing (BR-03-005).</summary>
    public required bool IsActive { get; init; }

    /// <summary><c>OTC</c>, <c>PrescriptionOnly</c> or <c>Controlled</c>.</summary>
    public required string PrescriptionClass { get; init; }

    /// <summary>True for prescription-only and for controlled medicines.</summary>
    public bool RequiresPrescription => PrescriptionClass != "OTC";
    public bool IsControlled => PrescriptionClass == "Controlled";

    /// <summary><c>RoomTemperature</c>, <c>Refrigerated2To8C</c> or <c>Frozen</c>.</summary>
    public required string StorageCondition { get; init; }
    public bool IsRefrigerated => StorageCondition == "Refrigerated2To8C";

    /// <summary>Base units in one pack. Stock is always counted in base units.</summary>
    public required int PackSize { get; init; }
    public required bool AllowSplitPack { get; init; }
    public required string BaseUnitNameEn { get; init; }
    public string? BaseUnitNameAr { get; init; }

    /// <summary>Low-stock threshold in base units when the branch has none of its own.</summary>
    public int? DefaultMinStock { get; init; }
    public required Guid TaxCategoryId { get; init; }
    public required string TaxCategoryCode { get; init; }
    public required decimal TaxRatePercent { get; init; }

    /// <summary>Branch override, or else the organization price.</summary>
    public required decimal PackPrice { get; init; }

    /// <summary>Price of one base unit, explicit or derived; null when the pack may not be split.</summary>
    public decimal? BaseUnitPrice { get; init; }

    /// <summary>For the allergy check. Empty means that the composition is unknown, not that it is safe.</summary>
    public required IReadOnlyList<CatalogIngredient> ActiveIngredients { get; init; }

    /// <summary>Per base unit, for information only. Show it only to holders of <c>catalog.costs.read</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LastPurchaseCost { get; init; }
}

/// <summary>Read access to the medicine catalog for other modules.</summary>
public interface ICatalogQueries
{
    /// <summary>
    /// The medicines with these ids; unknown ids are missing from the result. Prices are for <paramref name="branchId"/>,
    /// or the organization prices when it is null. Pass the transaction of a running operation so that the facts it
    /// acts on are read there.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, CatalogMedicine>> GetMedicinesAsync(
        Guid organizationId, Guid? branchId, IReadOnlyCollection<Guid> medicineIds, DbTransaction? transaction, CancellationToken cancellationToken);

    /// <summary>
    /// Ids of the medicines, active or not, in the order of their English names. <paramref name="search"/> matches the start of
    /// any word of the names, or a whole code or barcode. A category includes its subcategories.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindIdsAsync(Guid organizationId, string? search, Guid? categoryId, CancellationToken cancellationToken);

    /// <summary>The medicines with these codes or barcodes, active or not. Unknown texts are missing from the result.</summary>
    Task<IReadOnlyDictionary<string, Guid>> FindByCodesAsync(Guid organizationId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>The default low-stock threshold of every active medicine that has one, in base units (FR-03-011).</summary>
    Task<IReadOnlyDictionary<Guid, int>> GetDefaultMinStocksAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>The medicines that are not active.</summary>
    Task<IReadOnlySet<Guid>> GetInactiveIdsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>The medicine with a scanned or typed barcode, active or not; null when no medicine has it.</summary>
    Task<Guid?> FindByBarcodeAsync(Guid organizationId, string barcode, CancellationToken cancellationToken);
}
