using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;

/// <summary>Why stock goes back (FR-05-042).</summary>
public static class SupplierReturnReason
{
    public static IReadOnlyList<string> All { get; } = ["Expired", "NearExpiry", "Damaged", "Recall", "Overstock", "WrongItem", "Other"];
}

/// <param name="Quantity">Base units.</param>
/// <param name="BatchId">Leave it out: the batches that expire first are taken, as many as are needed.</param>
public sealed record SupplierReturnLineInput(Guid? MedicineId, int? Quantity, Guid? BatchId);

/// <summary>A draft return as sent by the client. An update replaces the header and all lines.</summary>
public sealed record SupplierReturnInput(Guid? SupplierId, string? ReasonCode, string? Notes, IReadOnlyList<SupplierReturnLineInput?>? Lines)
{
    private const int MaxLines = 200;
    private const int MaxQuantity = 1_000_000;

    /// <summary>The checked draft, or every field error (VR-05-027).</summary>
    internal Result<SupplierReturnDraft> Validate()
    {
        var errors = new List<(string, string)>();
        void Check(bool ok, string field, string code)
        {
            if (!ok) errors.Add((field, code));
        }

        var notes = Text.Clean(Notes);
        Check(SupplierId is not null, "supplierId", "COMMON.REQUIRED");
        Check(SupplierReturnReason.All.Contains(ReasonCode), "reasonCode", "COMMON.INVALID_ENUM");
        Check(notes is null or { Length: <= 1000 }, "notes", "COMMON.TOO_LONG");
        Check(Lines is null or { Count: <= MaxLines }, "lines", "PROCUREMENT.LINE_LIMIT_EXCEEDED");
        foreach (var (i, line) in (Lines ?? []).Index())
        {
            Check(line?.MedicineId is not null, $"lines[{i}].medicineId", "COMMON.REQUIRED");
            Check(line?.Quantity is >= 1 and <= MaxQuantity, $"lines[{i}].quantity", "PROCUREMENT.INVALID_QUANTITY");
        }

        return errors.Count > 0 ? Result<SupplierReturnDraft>.Failure(Errors.Validation([.. errors]))
            : Lines is not { Count: > 0 } ? Result<SupplierReturnDraft>.Failure(SupplierReturnErrors.NoLines)
            : Result<SupplierReturnDraft>.Success(new SupplierReturnDraft(SupplierId!.Value, ReasonCode!, notes, [.. Lines.Select(l => new SupplierReturnRequest(l!.MedicineId!.Value, l.Quantity!.Value, l.BatchId))]));
    }
}

/// <summary>A checked <see cref="SupplierReturnInput"/>.</summary>
internal sealed record SupplierReturnDraft(Guid SupplierId, string ReasonCode, string? Notes, IReadOnlyList<SupplierReturnRequest> Lines);
