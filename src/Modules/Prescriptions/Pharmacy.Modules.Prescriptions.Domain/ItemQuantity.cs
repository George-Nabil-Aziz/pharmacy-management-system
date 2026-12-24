namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>The prescribed quantity of an item (FR-08-009, FR-08-010).</summary>
public static class ItemQuantity
{
    public const string Pack = "Pack";
    public const string BaseUnit = "BaseUnit";

    public static bool IsValid(int? quantity) => quantity is >= 1 and <= 9999;

    public static bool IsValidUnit(string? unit) => unit is Pack or BaseUnit;

    /// <summary>Stock and dispensing count in base units, for example tablets.</summary>
    public static int ToBaseUnits(int quantity, string unit, int packSize) => unit == Pack ? quantity * packSize : quantity;
}
