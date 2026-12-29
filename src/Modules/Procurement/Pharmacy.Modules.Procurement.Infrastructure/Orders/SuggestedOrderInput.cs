using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <param name="ExpectedUnitCostPerPack">Left out: the last purchase cost, for a user who may see it.</param>
public sealed record SuggestedOrderLineInput(Guid? MedicineId, Guid? SupplierId, int? OrderedPacks, decimal? ExpectedUnitCostPerPack);

/// <summary>The suggestions that the user chose, each with the supplier who shall deliver it (FR-05-052).</summary>
public sealed record SuggestedOrdersInput(IReadOnlyList<SuggestedOrderLineInput?>? Lines)
{
    /// <summary>The rules of an order line, and a supplier for each of them.</summary>
    internal Result<IReadOnlyList<(Guid SupplierId, OrderDraftLine Line)>> Validate(DateOnly businessDate)
    {
        var lines = Lines ?? [];
        var asOrder = new PurchaseOrderInput(Guid.Empty, null, null, [.. lines.Select(l => l is null ? null : new PurchaseOrderLineInput(l.MedicineId, l.OrderedPacks, 0, l.ExpectedUnitCostPerPack))]).Validate(businessDate);
        var errors = (asOrder.Error?.FieldErrors ?? new Dictionary<string, string[]>()).SelectMany(e => e.Value.Select(code => (e.Key, code))).ToList();
        if (lines.Count == 0)
        {
            errors.Add(("lines", "COMMON.REQUIRED"));
        }

        errors.AddRange(lines.Index().Where(l => l.Item?.SupplierId is null).Select(l => ($"lines[{l.Index}].supplierId", "COMMON.REQUIRED")));
        return errors.Count > 0
            ? Result<IReadOnlyList<(Guid, OrderDraftLine)>>.Failure(Errors.Validation([.. errors]))
            : Result<IReadOnlyList<(Guid, OrderDraftLine)>>.Success([.. asOrder.Value!.Lines.Zip(lines, (line, input) => (input!.SupplierId!.Value, line))]);
    }
}

public sealed record SuggestedOrder(Guid Id, string Number, ReceiptSupplier Supplier, int LineCount, decimal TotalAmount);

public sealed record SuggestedOrders(IReadOnlyList<SuggestedOrder> Items);
