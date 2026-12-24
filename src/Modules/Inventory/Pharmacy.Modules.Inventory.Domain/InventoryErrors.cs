using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>Error catalog of the module (SPEC-04 §12).</summary>
public static class InventoryErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The record was not found.", ErrorKind.NotFound);

    /// <summary>409 with what was missing, as <c>shortages</c>.</summary>
    public static Error InsufficientStock(IReadOnlyList<object> shortages)
        => new("INVENTORY.INSUFFICIENT_STOCK", "There is not enough stock.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["shortages"] = shortages });

    public static readonly Error ReservationConflict = new("INVENTORY.RESERVATION_CONFLICT", "Part of this stock is reserved.", ErrorKind.Conflict);
}
