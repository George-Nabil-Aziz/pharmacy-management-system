using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <param name="ExpectedUnitCostPerPack">Left out: the last purchase cost, for a user who may see it.</param>
public sealed record PurchaseOrderLineInput(Guid? MedicineId, int? OrderedPacks, int? ExpectedBonusPacks, decimal? ExpectedUnitCostPerPack);

/// <summary>A draft purchase order as sent by the client. An update replaces the header and all lines.</summary>
public sealed record PurchaseOrderInput(Guid? SupplierId, DateOnly? ExpectedDeliveryDate, string? Notes, IReadOnlyList<PurchaseOrderLineInput?>? Lines)
{
    private const int MaxLines = 500;
    private const int MaxPacks = 100_000;

    /// <summary>The checked and trimmed draft, or every field error (VR-05-021, VR-05-022).</summary>
    internal Result<OrderDraft> Validate(DateOnly businessDate)
    {
        var errors = new List<(string, string)>();
        void Check(bool ok, string field, string code)
        {
            if (!ok) errors.Add((field, code));
        }

        var notes = Text.Clean(Notes);
        Check(SupplierId is not null, "supplierId", "COMMON.REQUIRED");
        Check(notes is null or { Length: <= 1000 }, "notes", "COMMON.TOO_LONG");
        Check(ExpectedDeliveryDate is null || ExpectedDeliveryDate >= businessDate, "expectedDeliveryDate", "PROCUREMENT.EXPECTED_DATE_INVALID");
        Check(Lines is null or { Count: <= MaxLines }, "lines", "PROCUREMENT.LINE_LIMIT_EXCEEDED");

        var lines = new List<OrderDraftLine>();
        var medicines = new HashSet<Guid>();
        foreach (var (i, input) in (Lines ?? []).Index())
        {
            var prefix = $"lines[{i}].";
            var line = new OrderDraftLine(input?.MedicineId ?? default, input?.OrderedPacks ?? 0, input?.ExpectedBonusPacks ?? 0, input?.ExpectedUnitCostPerPack);
            lines.Add(line);

            Check(line.MedicineId != default, prefix + "medicineId", "COMMON.REQUIRED");
            Check(line.MedicineId == default || medicines.Add(line.MedicineId), prefix + "medicineId", "PROCUREMENT.PURCHASE_ORDER_DUPLICATE_MEDICINE");
            Check(line.OrderedPacks is > 0 and <= MaxPacks, prefix + "orderedPacks", "PROCUREMENT.INVALID_QUANTITY");
            Check(line.ExpectedBonusPacks is >= 0 and <= MaxPacks, prefix + "expectedBonusPacks", "PROCUREMENT.INVALID_QUANTITY");
            Check(line.ExpectedUnitCostPerPack is null || (line.ExpectedUnitCostPerPack is > 0 and <= 1_000_000 && decimal.Round(line.ExpectedUnitCostPerPack.Value, 4) == line.ExpectedUnitCostPerPack),
                prefix + "expectedUnitCostPerPack", "PROCUREMENT.INVALID_UNIT_COST");
        }

        return errors.Count > 0
            ? Result<OrderDraft>.Failure(Errors.Validation([.. errors]))
            : Result<OrderDraft>.Success(new OrderDraft(SupplierId!.Value, ExpectedDeliveryDate, notes, lines));
    }
}

/// <summary>A checked <see cref="PurchaseOrderInput"/>.</summary>
internal sealed record OrderDraft(Guid SupplierId, DateOnly? ExpectedDeliveryDate, string? Notes, IReadOnlyList<OrderDraftLine> Lines);

internal sealed record OrderDraftLine(Guid MedicineId, int OrderedPacks, int ExpectedBonusPacks, decimal? ExpectedUnitCostPerPack);
