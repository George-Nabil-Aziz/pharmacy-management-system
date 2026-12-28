using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>Error catalog of the module (SPEC-04 §12).</summary>
public static class InventoryErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The record was not found.", ErrorKind.NotFound);

    public static readonly Error PriceNotPermitted = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to change prices.", ErrorKind.Forbidden);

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

    public static readonly Error BatchMetadataLocked
        = new("INVENTORY.BATCH_METADATA_LOCKED", "This batch already has movements. Correct it with a reclassification adjustment.", ErrorKind.Conflict);

    public static readonly Error BatchExists = new("INVENTORY.BATCH_EXISTS", "The same batch exists already. Move the stock with a reclassification adjustment.", ErrorKind.Conflict);

    /// <summary>The batch page has no approval, and expired stock becomes sellable only with one (BR-04-035).</summary>
    public static readonly Error ExpiredBatchNeedsAdjustment = new("INVENTORY.EXPIRED_BATCH_NEEDS_ADJUSTMENT",
        "This batch has expired. Making it sellable again needs approval: use a reclassification in a stock adjustment.", ErrorKind.Conflict);

    /// <summary>422: a number that is blocked gets no new stock, and blocked stock does not become sellable by another way than its release (BR-05-009, BR-04-027).</summary>
    public static Error BatchQuarantined(IReadOnlyList<object> batches)
        => new("INVENTORY.BATCH_QUARANTINED", "This batch number is in quarantine.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["batches"] = batches });

    public static Error MedicineInactive(Guid medicineId)
        => new("INVENTORY.MEDICINE_INACTIVE", "An inactive medicine cannot get new stock.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["medicineId"] = medicineId });

    /// <summary>The quantities of the document are wrong now, so it must be entered again.</summary>
    public static Error PackSizeChanged(Guid medicineId)
        => new("INVENTORY.PACK_SIZE_CHANGED", "The pack size of a medicine changed after the document was entered.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["medicineId"] = medicineId });

    /// <summary>409: what the user wants is not possible in the present status of the document.</summary>
    public static Error InvalidTransition(string status)
        => new("INVENTORY.INVALID_STATE_TRANSITION", "This is not possible in the present status of the document.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["status"] = status });

    public static readonly Error SelfApprovalNotAllowed = new("INVENTORY.SELF_APPROVAL_NOT_ALLOWED", "Another person has to decide about your document.", ErrorKind.Forbidden);

    /// <summary>Code of a field: the count is not between the start and now (VR-04-018).</summary>
    public const string CountedAtInvalid = "INVENTORY.COUNTED_AT_INVALID";

    public static readonly Error StocktakeScopeInvalid
        = new("INVENTORY.STOCKTAKE_SCOPE_INVALID", "A cycle count needs a medicine or category, and a full count has none.", ErrorKind.Unprocessable);

    /// <summary>409 with up to 50 batches that another open stocktake counts, as <c>batches</c>.</summary>
    public static Error StocktakeScopeOverlap(IReadOnlyList<object> batches)
        => new("INVENTORY.STOCKTAKE_SCOPE_OVERLAP", "Another stocktake is counting some of these batches.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["batches"] = batches });

    public static readonly Error StocktakeLineExists = new("INVENTORY.STOCKTAKE_LINE_EXISTS", "This batch is already in the list.", ErrorKind.Conflict);

    /// <summary>422 with up to 50 of the lines that nobody counted, as <c>lines</c>.</summary>
    public static Error StocktakeIncomplete(IReadOnlyList<object> lines, int total)
        => new("INVENTORY.STOCKTAKE_INCOMPLETE", "Some lines are neither counted nor excluded.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["lines"] = lines, ["totalCount"] = total });

    /// <summary>409 with the lines whose difference no longer fits the stock, as <c>lines</c>. They have to be counted again.</summary>
    public static Error StocktakeVarianceConflict(IReadOnlyList<object> lines)
        => new("INVENTORY.STOCKTAKE_VARIANCE_CONFLICT", "The stock of some lines changed too much since the count.", ErrorKind.Conflict, Extensions: new Dictionary<string, object?> { ["lines"] = lines });

    /// <summary>422 with the found lines that need a cost before they become stock, as <c>lines</c>.</summary>
    public static Error StocktakeCostMissing(IReadOnlyList<object> lines)
        => new("INVENTORY.STOCKTAKE_COST_MISSING", "Found batches need a cost.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["lines"] = lines });

    public static readonly Error DifferencesNotPermitted = new("IDENTITY.PERMISSION_DENIED", "Only approvers may see the differences.", ErrorKind.Forbidden);

    public static readonly Error CostNotPermitted = new("IDENTITY.PERMISSION_DENIED", "Only approvers may set the cost of a found batch.", ErrorKind.Forbidden);

    public static readonly Error ReclassificationInvalid
        = new("INVENTORY.RECLASSIFICATION_INVALID", "A reclassification needs another batch number or expiry date of the same medicine.", ErrorKind.Unprocessable);

    public static Error WriteOffNotExpired(Guid batchId)
        => new("INVENTORY.WRITE_OFF_NOT_EXPIRED", "This batch has not expired.", ErrorKind.Unprocessable, Extensions: new Dictionary<string, object?> { ["batchId"] = batchId });

    public static readonly Error NothingExpired = new("INVENTORY.NO_EXPIRED_STOCK", "No expired stock is left.", ErrorKind.Unprocessable);

    public static readonly Error NothingToReconcile = new("INVENTORY.NOTHING_TO_RECONCILE", "There is no stock yet.", ErrorKind.Unprocessable);

    public static readonly Error OpeningBalanceLocked = new("INVENTORY.OPENING_BALANCE_LOCKED", "The opening balances of this branch are closed.", ErrorKind.Conflict);

    public static Error ImportFileInvalid(string reason)
        => new("INVENTORY.IMPORT_FILE_INVALID", "The file cannot be imported.", ErrorKind.Validation, Extensions: new Dictionary<string, object?> { ["reason"] = reason });

    public static Error ImportValidationFailed(IReadOnlyList<object> rowErrors, int total)
        => new("INVENTORY.IMPORT_VALIDATION_FAILED", "Some rows are not valid. Nothing was imported.", ErrorKind.Unprocessable,
            Extensions: new Dictionary<string, object?> { ["rowErrors"] = rowErrors, ["totalErrorCount"] = total });

    /// <summary>Exports in the background come with the reports of V1.</summary>
    public static readonly Error ExportTooLarge = new("INVENTORY.EXPORT_TOO_LARGE", "The export has more than 100,000 rows. Choose a shorter period.", ErrorKind.Unprocessable);

    /// <summary>Only typing mistakes get here: a balance can hold two thousand million units.</summary>
    public static readonly Error BalanceTooLarge = new("INVENTORY.INVALID_QUANTITY", "A batch cannot hold this quantity.", ErrorKind.Unprocessable);

    public static readonly Error ReservationConflict = new("INVENTORY.RESERVATION_CONFLICT", "Part of this stock is reserved.", ErrorKind.Conflict);
}
