using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>Error catalog of the module (SPEC-04 §12).</summary>
public static class InventoryErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The record was not found.", ErrorKind.NotFound);

    /// <summary>409 with what was missing, as <c>shortages</c>.</summary>
    public static Error InsufficientStock(IReadOnlyList<object> shortages)
        => new("INVENTORY.INSUFFICIENT_STOCK", "There is not enough stock.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["shortages"] = shortages });

    /// <summary>422 with the reason, for example <c>Expired</c>.</summary>
    public static Error BatchNotSellable(Guid batchId, string reason)
        => new("INVENTORY.BATCH_NOT_SELLABLE", "This batch may not be sold.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["batchId"] = batchId, ["reason"] = reason });

    public static readonly Error FefoOverrideNotPermitted
        = new("INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED", "You may not choose another batch than the first to expire.", ErrorKind.Forbidden);

    public static Error ExpiryMismatch(Guid medicineId, string batchNumber, DateOnly existing)
        => new("INVENTORY.BATCH_EXPIRY_MISMATCH", "This batch number is known with another expiry date.", ErrorKind.Unprocessable,
            Extensions: new Dictionary<string, object?> { ["medicineId"] = medicineId, ["batchNumber"] = batchNumber, ["existingExpiryDate"] = existing });

    public static Error MedicineInactive(Guid medicineId)
        => new("INVENTORY.MEDICINE_INACTIVE", "An inactive medicine cannot get new stock.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["medicineId"] = medicineId });

    /// <summary>The quantities of the document are wrong now, so it must be entered again.</summary>
    public static Error PackSizeChanged(Guid medicineId)
        => new("INVENTORY.PACK_SIZE_CHANGED", "The pack size of a medicine changed after the document was entered.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["medicineId"] = medicineId });

    /// <summary>Exports in the background come with the reports of V1.</summary>
    public static readonly Error ExportTooLarge = new("INVENTORY.EXPORT_TOO_LARGE", "The export has more than 100,000 rows. Choose a shorter period.", ErrorKind.Unprocessable);

    public static readonly Error ReservationConflict = new("INVENTORY.RESERVATION_CONFLICT", "Part of this stock is reserved.", ErrorKind.Conflict);
}
