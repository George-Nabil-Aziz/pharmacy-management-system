using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <param name="ExpiryDate"><c>2028-11-30</c>, or <c>11/2028</c> for the last day of that month.</param>
/// <param name="ShelfLifeOverrideReason">Why a batch below the minimum shelf life is accepted. The permission is checked when the receipt is posted.</param>
public sealed record ReceiptLineInput(
    Guid? MedicineId, string? BatchNumber, string? ExpiryDate, DateOnly? ManufactureDate, int? PaidPacks, int? BonusPacks, decimal? UnitCostPerPack, decimal? DiscountPercent, string? ShelfLifeOverrideReason);

/// <summary>A draft goods receipt as sent by the client. An update replaces the header and all lines.</summary>
/// <param name="PurchaseOrderId">The order the goods were ordered with; every medicine must be in it.</param>
public sealed record ReceiptInput(
    Guid? SupplierId, string? SupplierDeliveryNoteNumber, string? SupplierInvoiceReference, DateOnly? SupplierDeliveryDate, string? Notes, IReadOnlyList<ReceiptLineInput?>? Lines, Guid? PurchaseOrderId = null)
{
    private const int MaxLines = 500;
    private const int MaxPacks = 100_000;
    private const int MaxDaysSinceDelivery = 90;

    /// <summary>The checked and trimmed draft, or every field error (VR-05-008 … VR-05-016). Whether the stock may be received is decided later, by <see cref="ReceiptChecks"/>.</summary>
    internal Result<ReceiptDraft> Validate(DateOnly businessDate)
    {
        var errors = new List<(string, string)>();
        void Check(bool ok, string field, string code)
        {
            if (!ok) errors.Add((field, code));
        }

        var (note, reference, notes) = (Text.Clean(SupplierDeliveryNoteNumber), Text.Clean(SupplierInvoiceReference), Text.Clean(Notes));
        Check(SupplierId is not null, "supplierId", "COMMON.REQUIRED");
        Check(note is null or { Length: <= 50 }, "supplierDeliveryNoteNumber", "COMMON.TOO_LONG");
        Check(reference is null or { Length: <= 50 }, "supplierInvoiceReference", "COMMON.TOO_LONG");
        Check(notes is null or { Length: <= 1000 }, "notes", "COMMON.TOO_LONG");
        Check(SupplierDeliveryDate <= businessDate && SupplierDeliveryDate >= businessDate.AddDays(-MaxDaysSinceDelivery), "supplierDeliveryDate", "PROCUREMENT.RECEIPT_DATE_INVALID");
        Check(Lines is null or { Count: <= MaxLines }, "lines", "PROCUREMENT.LINE_LIMIT_EXCEEDED");

        var lines = new List<DraftLine>();
        foreach (var (i, input) in (Lines ?? []).Index())
        {
            var prefix = $"lines[{i}].";
            var line = new DraftLine(
                input?.MedicineId ?? default, (input?.BatchNumber ?? "").Trim(), BatchFormat.ParseExpiry(input?.ExpiryDate) ?? default, input?.ManufactureDate,
                input?.PaidPacks ?? 0, input?.BonusPacks ?? 0, input?.UnitCostPerPack ?? 0, input?.DiscountPercent ?? 0, Text.Clean(input?.ShelfLifeOverrideReason));
            lines.Add(line);

            Check(line.MedicineId != default, prefix + "medicineId", "COMMON.REQUIRED");
            Check(BatchFormat.IsValidNumber(BatchFormat.NormalizeNumber(line.BatchNumber)), prefix + "batchNumber", "PROCUREMENT.BATCH_NUMBER_INVALID");
            Check(line.ExpiryDate != default && line.ExpiryDate <= businessDate.AddYears(15), prefix + "expiryDate", "PROCUREMENT.EXPIRY_DATE_INVALID");
            Check(line.ManufactureDate is null || (line.ManufactureDate < line.ExpiryDate && line.ManufactureDate <= businessDate), prefix + "manufactureDate", "PROCUREMENT.MANUFACTURE_DATE_INVALID");
            Check(line.PaidPacks is >= 0 and <= MaxPacks && line.BonusPacks is >= 0 and <= MaxPacks && line.PaidPacks + line.BonusPacks > 0, prefix + "paidPacks", "PROCUREMENT.INVALID_QUANTITY");
            Check(line.UnitCostPerPack is >= 0 and <= 1_000_000 && (line.UnitCostPerPack > 0 || line.PaidPacks <= 0) && decimal.Round(line.UnitCostPerPack, 4) == line.UnitCostPerPack,
                prefix + "unitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST");
            Check(line.DiscountPercent is >= 0 and <= 100 && decimal.Round(line.DiscountPercent, 2) == line.DiscountPercent, prefix + "discountPercent", "PROCUREMENT.INVALID_DISCOUNT");
            Check(line.ShelfLifeOverrideReason is null or { Length: >= 10 and <= 500 }, prefix + "shelfLifeOverrideReason", "PROCUREMENT.REASON_REQUIRED");
        }

        return errors.Count > 0
            ? Result<ReceiptDraft>.Failure(Errors.Validation([.. errors]))
            : Result<ReceiptDraft>.Success(new ReceiptDraft(SupplierId!.Value, note, reference, SupplierDeliveryDate!.Value, notes, lines, PurchaseOrderId));
    }
}

/// <summary>A checked <see cref="ReceiptInput"/>.</summary>
internal sealed record ReceiptDraft(
    Guid SupplierId, string? SupplierDeliveryNoteNumber, string? SupplierInvoiceReference, DateOnly SupplierDeliveryDate, string? Notes, IReadOnlyList<DraftLine> Lines, Guid? PurchaseOrderId);

internal sealed record DraftLine(
    Guid MedicineId, string BatchNumber, DateOnly ExpiryDate, DateOnly? ManufactureDate, int PaidPacks, int BonusPacks, decimal UnitCostPerPack, decimal DiscountPercent, string? ShelfLifeOverrideReason);
