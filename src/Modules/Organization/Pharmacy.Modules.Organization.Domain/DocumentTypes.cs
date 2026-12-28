namespace Pharmacy.Modules.Organization.Domain;

/// <summary>The kinds of numbered documents and the prefix of their numbers (SPEC-02 §8.3).</summary>
public static class DocumentTypes
{
    public static IReadOnlyList<(string Name, string Prefix)> All { get; } =
    [
        ("SalesInvoice", "INV"),
        ("SalesReturn", "RET"),
        ("GoodsReceipt", "RCV"),
        ("PurchaseOrder", "PO"),
        ("SupplierInvoice", "SINV"),
        ("SupplierReturn", "SRT"),
        ("SupplierPayment", "SPY"),
        ("StockTransfer", "TRF"),
        ("StockAdjustment", "ADJ"),
        ("Prescription", "RX"),
    ];
}
