using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Catalog.Infrastructure;

/// <summary>Error catalog of the module (SPEC-03 §12).</summary>
public static class CatalogErrors
{
    public static readonly Error ReferenceNotFound = new("CATALOG.REFERENCE_DATA_NOT_FOUND", "The item was not found.", ErrorKind.NotFound);
    public static readonly Error ReferenceInUse = new("CATALOG.REFERENCE_DATA_IN_USE", "The item is used and cannot be deleted. Deactivate it instead.", ErrorKind.Conflict);
    public static readonly Error ReferenceInactive = new("CATALOG.REFERENCE_DATA_INACTIVE", "The item is not active.", ErrorKind.Unprocessable);
    public static readonly Error CategoryTooDeep = new("CATALOG.CATEGORY_DEPTH_EXCEEDED", "Categories can have at most three levels.", ErrorKind.Unprocessable);
    public static readonly Error CategoryCycle = new("CATALOG.CATEGORY_CYCLE", "A category cannot be moved under itself.", ErrorKind.Unprocessable);
    public static readonly Error CategoryHasActiveChildren = new("CATALOG.CATEGORY_HAS_ACTIVE_CHILDREN", "Deactivate the child categories first.", ErrorKind.Conflict);
    public static readonly Error TaxCategoryIsDefault = new("CATALOG.TAX_CATEGORY_IS_DEFAULT", "The default tax category cannot be deactivated.", ErrorKind.Conflict);
    public static readonly Error MedicineNotFound = new("CATALOG.MEDICINE_NOT_FOUND", "The medicine was not found.", ErrorKind.NotFound);
    public static readonly Error ClassifyPermissionRequired = new("CATALOG.CLASSIFY_PERMISSION_REQUIRED", "You may only create prescription-only medicines.", ErrorKind.Forbidden);
    public static readonly Error UseClassificationEndpoint = new("CATALOG.USE_CLASSIFICATION_ENDPOINT", "Change the classification with its own operation and a reason.", ErrorKind.Unprocessable);
    public static readonly Error PackSizeChangeBlocked = new("CATALOG.PACK_SIZE_CHANGE_BLOCKED", "The pack size cannot change while the medicine is in stock.", ErrorKind.Conflict);
    public static readonly Error PossibleDuplicate = new("CATALOG.POSSIBLE_DUPLICATE", "A medicine with the same name, dosage form and strength exists.", ErrorKind.Conflict);
    public static readonly Error BarcodeNotFound = new("CATALOG.BARCODE_NOT_FOUND", "No medicine has this barcode.", ErrorKind.NotFound);
    public static readonly Error BarcodeDuplicate = new("CATALOG.BARCODE_DUPLICATE", "This barcode belongs to another medicine.", ErrorKind.Conflict);
    public static readonly Error BarcodeLimitExceeded = new("CATALOG.BARCODE_LIMIT_EXCEEDED", "A medicine can have at most 10 barcodes.", ErrorKind.Unprocessable);
    public static readonly Error BarcodeSequenceExhausted = new("CATALOG.BARCODE_SEQUENCE_EXHAUSTED", "All numbers for generated barcodes are used.", ErrorKind.Conflict);
    public static readonly Error PriceChangeConfirmationRequired = new("CATALOG.PRICE_CHANGE_CONFIRMATION_REQUIRED", "This is a large price change. Confirm it to continue.", ErrorKind.Unprocessable);
    public static readonly Error BranchPriceOverrideDisabled = new("CATALOG.BRANCH_PRICE_OVERRIDE_DISABLED", "Branch prices are turned off in the settings.", ErrorKind.Conflict);
    public static readonly Error SearchQueryTooShort = new("CATALOG.SEARCH_QUERY_TOO_SHORT", "Type at least two characters.", ErrorKind.Unprocessable);
    public static readonly Error MedicineHasStock = new("CATALOG.MEDICINE_HAS_STOCK", "The medicine is in stock. Confirm that you want to deactivate it.", ErrorKind.Conflict);
    public static readonly Error MedicineInUse = new("CATALOG.MEDICINE_IN_USE", "The medicine is used in stock or documents. Deactivate it instead.", ErrorKind.Conflict);
    public static readonly Error MedicineInactive = new("CATALOG.MEDICINE_INACTIVE", "The medicine is not active.", ErrorKind.Unprocessable);
    public static readonly Error LabelLimitExceeded = new("CATALOG.LABEL_LIMIT_EXCEEDED", "Print at most 500 medicines, 100 copies of each and 2,000 labels at a time.", ErrorKind.Unprocessable);
    public static readonly Error AlternativeSelfReference = new("CATALOG.ALTERNATIVE_SELF_REFERENCE", "A medicine is not an alternative to itself.", ErrorKind.Unprocessable);
    public static readonly Error AlternativeDuplicate = new("CATALOG.ALTERNATIVE_DUPLICATE", "This alternative is already linked.", ErrorKind.Conflict);
    public static readonly Error AlternativeLimitExceeded = new("CATALOG.ALTERNATIVE_LIMIT_EXCEEDED", "A medicine can have at most 20 alternatives.", ErrorKind.Unprocessable);
    public static readonly Error ImportJobNotFound = new("CATALOG.IMPORT_JOB_NOT_FOUND", "The import was not found, or its report is older than 30 days.", ErrorKind.NotFound);
    public static readonly Error ImportInProgress = new("CATALOG.IMPORT_IN_PROGRESS", "Another import is running. Wait until it has ended.", ErrorKind.Conflict);
    public static readonly Error ImportHasErrors = new("CATALOG.IMPORT_HAS_ERRORS", "Some rows are wrong. Nothing was imported.", ErrorKind.Unprocessable);
    public static readonly Error CodeDuplicate = new("CATALOG.CODE_DUPLICATE", "This code is already used.", ErrorKind.Conflict);
    private static readonly Error NameDuplicate = new("CATALOG.NAME_DUPLICATE", "This name is already used.", ErrorKind.Conflict);

    /// <summary>
    /// Runs a write in a transaction and turns a unique violation into its documented 409, and a foreign key violation
    /// into <paramref name="whenReferenced"/>. The database decides, so simultaneous requests get the same clean answer.
    /// </summary>
    internal static async Task<Result<T>> WriteAsync<T>(this Db db, Func<DbSession, Task<Result<T>>> operation, CancellationToken ct, Error? whenReferenced = null)
    {
        try
        {
            return await db.TransactAsync(operation, ct);
        }
        catch (PostgresException ex) when (Translate(ex, whenReferenced) is { } error)
        {
            return Result<T>.Failure(error);
        }
    }

    private static Error? Translate(PostgresException ex, Error? whenReferenced) => ex.SqlState switch
    {
        PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation => whenReferenced,
        PostgresErrorCodes.UniqueViolation when ex.ConstraintName!.EndsWith("_code", StringComparison.Ordinal) => CodeDuplicate,
        PostgresErrorCodes.UniqueViolation when ex.ConstraintName!.Contains("_name_", StringComparison.Ordinal) => NameDuplicate,
        _ => null,
    };
}
