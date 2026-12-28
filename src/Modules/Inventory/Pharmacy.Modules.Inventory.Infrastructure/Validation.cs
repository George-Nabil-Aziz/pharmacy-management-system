using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>Collects every invalid field of a request (SPEC-04 §9).</summary>
internal sealed class FieldErrors
{
    private readonly List<(string Field, string Code)> _errors = [];

    public void AddIf(bool invalid, string field, string code)
    {
        if (invalid)
        {
            _errors.Add((field, code));
        }
    }

    /// <summary>VR-04-001.</summary>
    public void Quantity(string field, int? value) => AddIf(value is not (>= 1 and <= BatchStock.MaxQuantity), field, "INVENTORY.INVALID_QUANTITY");

    /// <summary>VR-04-002 … VR-04-004 for a batch that brings stock in. <paramref name="allowExpired"/>: stock that is already on the shelf may be expired.</summary>
    public void Batch(string prefix, string batchNumber, DateOnly? expiry, decimal? unitCost, StockContext context, bool allowExpired)
    {
        AddIf(!BatchFormat.IsValidNumber(batchNumber), prefix + "batchNumber", "INVENTORY.BATCH_NUMBER_INVALID");
        AddIf(expiry is null || expiry > context.BusinessDate.AddYears(15) || (!allowExpired && expiry <= context.BusinessDate), prefix + "expiryDate", "INVENTORY.EXPIRY_DATE_INVALID");
        UnitCost(prefix + "unitCost", unitCost);
    }

    /// <summary>VR-04-004.</summary>
    public void UnitCost(string field, decimal? value) => AddIf(value is null || value < 0 || !IsAmount(value.Value), field, "INVENTORY.UNIT_COST_INVALID");

    /// <summary>VR-04-013: 10 to 500 characters.</summary>
    public void Reason(string field, string? value) => AddIf(value.Clean() is not { Length: >= 10 and <= 500 }, field, "INVENTORY.REASON_REQUIRED");

    /// <summary>VR-04-005.</summary>
    public void SellingPrice(string field, decimal? value) => AddIf(value is not null && (value <= 0 || !IsAmount(value.Value)), field, "INVENTORY.SELLING_PRICE_INVALID");

    private static bool IsAmount(decimal value) => value <= 9_999_999.9999m && decimal.Round(value, 4) == value;

    public IReadOnlyList<(string Field, string Code)> All => _errors;

    public Error? ToError() => _errors.Count == 0 ? null : Errors.Validation([.. _errors]);
}

internal static class Texts
{
    /// <summary>Trimmed text, or null when nothing is left.</summary>
    public static string? Clean(this string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A LIKE pattern for texts that start with <paramref name="prefix"/>.</summary>
    public static string StartsWithPattern(string prefix)
        => prefix.Replace("\\", @"\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
