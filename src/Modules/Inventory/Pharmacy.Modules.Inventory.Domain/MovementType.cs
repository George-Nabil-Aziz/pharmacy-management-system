namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>
/// Why stock changed (SPEC-04 §6.3). The type decides the sign and the kind of source document, so a movement with a wrong
/// sign or document cannot be written. A stocktake has one code for both directions. The types of transfers are added with
/// their feature.
/// </summary>
public sealed record MovementType
{
    public static readonly MovementType Receipt = new("Receipt", 1, "GoodsReceipt");
    public static readonly MovementType ReceiptReversal = new("ReceiptReversal", -1, "GoodsReceipt");
    public static readonly MovementType Sale = new("Sale", -1, "Sale");
    public static readonly MovementType SaleVoid = new("SaleVoid", 1, "Sale");
    public static readonly MovementType SalesReturn = new("SalesReturn", 1, "SalesReturn");
    public static readonly MovementType AdjustmentIncrease = new("AdjustmentIncrease", 1, "StockAdjustment");
    public static readonly MovementType AdjustmentDecrease = new("AdjustmentDecrease", -1, "StockAdjustment");
    public static readonly MovementType WriteOffDamaged = new("WriteOffDamaged", -1, "WriteOff");
    public static readonly MovementType WriteOffExpired = new("WriteOffExpired", -1, "WriteOff");
    public static readonly MovementType OpeningBalance = new("OpeningBalance", 1, "OpeningBalance");
    public static readonly MovementType SupplierReturn = new("SupplierReturn", -1, "SupplierReturn");
    public static readonly MovementType StocktakeSurplus = new("StocktakeVariance", 1, "Stocktake");
    public static readonly MovementType StocktakeShortage = new("StocktakeVariance", -1, "Stocktake");

    public static IReadOnlyList<MovementType> All { get; } =
        [Receipt, ReceiptReversal, Sale, SaleVoid, SalesReturn, AdjustmentIncrease, AdjustmentDecrease, WriteOffDamaged, WriteOffExpired, OpeningBalance, SupplierReturn, StocktakeSurplus, StocktakeShortage];

    private MovementType(string code, int sign, string sourceDocumentType) => (Code, Sign, SourceDocumentType) = (code, sign, sourceDocumentType);

    public string Code { get; }

    public int Sign { get; }

    public string SourceDocumentType { get; }

    public bool AddsStock => Sign > 0;
}
