using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <param name="GoodsReceiptLineId">The received line that the supplier charges for.</param>
public sealed record InvoiceLineInput(Guid? GoodsReceiptLineId, int? InvoicedPacks, decimal? UnitCostPerPack, decimal? DiscountPercent);

/// <summary>A draft supplier invoice as sent by the client. An update replaces the header and all lines.</summary>
/// <param name="DueDate">Without one, the invoice date plus the payment terms of the supplier.</param>
/// <param name="SupplierStatedTotal">The total printed on the invoice; it is compared with the calculated one.</param>
public sealed record InvoiceInput(
    Guid? SupplierId, string? SupplierInvoiceNumber, DateOnly? InvoiceDate, DateOnly? DueDate, decimal? SupplierStatedTotal, decimal? HeaderDiscountAmount, string? Notes, IReadOnlyList<InvoiceLineInput?>? Lines)
{
    private const int MaxLines = 500;
    private const int MaxPacks = 100_000;
    private const decimal MaxAmount = 100_000_000_000_000m;

    /// <summary>The checked and trimmed draft, or every field error (VR-05-023 … VR-05-026).</summary>
    internal Result<InvoiceDraft> Validate(DateOnly businessDate)
    {
        var errors = new List<(string, string)>();
        void Check(bool ok, string field, string code)
        {
            if (!ok) errors.Add((field, code));
        }

        static bool IsAmount(decimal value) => value is >= 0 and <= MaxAmount && decimal.Round(value, 2) == value;

        // The same digits however they were typed, so that one invoice is not entered twice.
        var (number, notes) = (Text.Clean(BatchFormat.LatinDigits(SupplierInvoiceNumber)), Text.Clean(Notes));
        Check(SupplierId is not null, "supplierId", "COMMON.REQUIRED");
        Check(number is not null, "supplierInvoiceNumber", "COMMON.REQUIRED");
        Check(number is null or { Length: <= 50 }, "supplierInvoiceNumber", "COMMON.TOO_LONG");
        Check(InvoiceDate <= businessDate, "invoiceDate", "PROCUREMENT.INVOICE_DATE_INVALID");
        Check(DueDate is null || InvoiceDate is null || DueDate >= InvoiceDate, "dueDate", "PROCUREMENT.INVOICE_DATE_INVALID");
        Check(SupplierStatedTotal is not null, "supplierStatedTotal", "COMMON.REQUIRED");
        Check(SupplierStatedTotal is null || IsAmount(SupplierStatedTotal.Value), "supplierStatedTotal", "COMMON.OUT_OF_RANGE");
        Check(IsAmount(HeaderDiscountAmount ?? 0), "headerDiscountAmount", "PROCUREMENT.INVALID_DISCOUNT");
        Check(notes is null or { Length: <= 1000 }, "notes", "COMMON.TOO_LONG");
        Check(Lines is { Count: > 0 }, "lines", "COMMON.REQUIRED");
        Check(Lines is null or { Count: <= MaxLines }, "lines", "PROCUREMENT.LINE_LIMIT_EXCEEDED");

        var lines = new List<InvoiceDraftLine>();
        var seen = new HashSet<Guid>();
        foreach (var (i, input) in (Lines ?? []).Index())
        {
            var prefix = $"lines[{i}].";
            var line = new InvoiceDraftLine(input?.GoodsReceiptLineId ?? default, input?.InvoicedPacks ?? 0, input?.UnitCostPerPack ?? -1, input?.DiscountPercent ?? 0);
            lines.Add(line);
            Check(line.ReceiptLineId != default, prefix + "goodsReceiptLineId", "COMMON.REQUIRED");
            Check(line.ReceiptLineId == default || seen.Add(line.ReceiptLineId), prefix + "goodsReceiptLineId", "COMMON.DUPLICATE");
            Check(line.Packs is >= 1 and <= MaxPacks, prefix + "invoicedPacks", "PROCUREMENT.INVALID_QUANTITY");
            Check(line.UnitCostPerPack is >= 0 and <= 1_000_000 && decimal.Round(line.UnitCostPerPack, 4) == line.UnitCostPerPack, prefix + "unitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST");
            Check(line.DiscountPercent is >= 0 and <= 100 && decimal.Round(line.DiscountPercent, 2) == line.DiscountPercent, prefix + "discountPercent", "PROCUREMENT.INVALID_DISCOUNT");
        }

        return errors.Count > 0
            ? Result<InvoiceDraft>.Failure(Errors.Validation([.. errors]))
            : Result<InvoiceDraft>.Success(new InvoiceDraft(SupplierId!.Value, number!, InvoiceDate!.Value, DueDate, SupplierStatedTotal!.Value, HeaderDiscountAmount ?? 0, notes, lines));
    }
}

/// <summary>A checked <see cref="InvoiceInput"/>.</summary>
internal sealed record InvoiceDraft(
    Guid SupplierId, string SupplierInvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate, decimal SupplierStatedTotal, decimal HeaderDiscountAmount, string? Notes, IReadOnlyList<InvoiceDraftLine> Lines);

internal sealed record InvoiceDraftLine(Guid ReceiptLineId, int Packs, decimal UnitCostPerPack, decimal DiscountPercent);
