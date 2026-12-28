using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <param name="AllocationId">The batch of the sale line; the latest expiry first when it is missing. Several entries for one sale line need it.</param>
/// <param name="Disposition"><c>Restocked</c> or <c>Discarded</c> when the item is inspected at once; otherwise it waits for the inspection.</param>
public sealed record ReturnLineInput(Guid? SaleLineId, int? QuantityBaseUnits, Guid? AllocationId = null, string? Disposition = null);

internal static class Dispositions
{
    public const string Pending = "PendingInspection";
    public const string Restocked = "Restocked";
    public const string Discarded = "Discarded";
}

internal sealed record PlannedLine(SoldSaleLine SaleLine, SoldBatch Batch, int Quantity, RefundShare Refund, string Disposition);

/// <summary>The lines of a return, one for each batch, with their refunds.</summary>
/// <param name="OtherReturnsTotal">Refunds of the other returns of the sale that were not rejected.</param>
internal sealed record ReturnPlan(IReadOnlyList<PlannedLine> Lines, decimal OtherReturnsTotal)
{
    public decimal RefundTotal => Lines.Sum(l => l.Refund.Amount);

    public decimal TaxRefundTotal => Lines.Sum(l => l.Refund.Tax);

    public bool HasControlledMedicine => Lines.Any(l => l.SaleLine.IsControlled);

    /// <summary>What a manager approves: these quantities for this refund, on top of what the other returns of the sale refund.</summary>
    public SaleOverrideRequest RequiredOverride(Guid saleId)
        => SaleOverrideRequest.Return(SaleOverrideContext.ReturnText(saleId, RefundTotal, OtherReturnsTotal, Lines.Select(l => (l.Batch.AllocationId, l.Quantity))));

    /// <summary>What is wrong with the lines on their own, or null.</summary>
    public static Error? Check(IReadOnlyList<ReturnLineInput?>? lines)
    {
        if (lines is not { Count: > 0 })
        {
            return Errors.Validation(("lines", "COMMON.REQUIRED"));
        }

        var errors = new List<(string, string)>();
        var ofSaleLine = lines.ToLookup(l => l?.SaleLineId);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line?.SaleLineId is null) errors.Add(($"lines[{i}].saleLineId", "COMMON.REQUIRED"));
            else if (ofSaleLine[line.SaleLineId].Count(l => l!.AllocationId is null || line.AllocationId is null || l.AllocationId == line.AllocationId) > 1) errors.Add(($"lines[{i}].allocationId", "COMMON.VALUE_INVALID"));
            if (line?.QuantityBaseUnits is not > 0) errors.Add(($"lines[{i}].quantityBaseUnits", "SALES.INVALID_QUANTITY"));
            if (line?.Disposition is not (null or Dispositions.Pending or Dispositions.Restocked or Dispositions.Discarded)) errors.Add(($"lines[{i}].disposition", "COMMON.VALUE_INVALID"));
        }

        return errors.Count > 0 ? Errors.Validation([.. errors]) : null;
    }

    /// <param name="lines">Checked with <see cref="Check"/>.</param>
    public static Result<ReturnPlan> Create(ReturnableSale sale, IReadOnlyList<ReturnLineInput> lines)
    {
        var unknown = lines.Select((l, i) => (Line: l, Index: i)).Where(l => sale.Lines.FirstOrDefault(s => s.Id == l.Line.SaleLineId) is not { } found
            || (l.Line.AllocationId is { } id && found.Batches.All(b => b.AllocationId != id))).ToList();
        if (unknown.Count > 0)
        {
            return Result<ReturnPlan>.Failure(Errors.Validation([.. unknown.Select(l => ($"lines[{l.Index}].saleLineId", "COMMON.REFERENCE_NOT_FOUND"))]));
        }

        var planned = new List<PlannedLine>();
        foreach (var group in lines.GroupBy(l => l.SaleLineId!.Value))
        {
            var line = sale.Lines.First(l => l.Id == group.Key);
            var parts = new List<(SoldBatch Batch, int Quantity, string Disposition)>();
            foreach (var input in group)
            {
                var from = line.Batches.Where(b => input.AllocationId is null || b.AllocationId == input.AllocationId).ToList();
                if (ReturnRules.TakeLatestExpiryFirst(from.Select(b => new ReturnableBatch(b.AllocationId, b.ExpiryDate, b.Returnable)), input.QuantityBaseUnits!.Value) is not { } taken)
                {
                    return Result<ReturnPlan>.Failure(SalesErrors.ReturnQuantityExceeded(line.Id, from.Sum(b => b.Returnable)));
                }

                parts.AddRange(taken.Select(t => (from.First(b => b.AllocationId == t.AllocationId), t.Quantity, input.Disposition ?? Dispositions.Pending)));
            }

            var shares = ReturnRules.Split(ReturnRules.Refund(line.Sold, parts.Sum(p => p.Quantity)), [.. parts.Select(p => p.Quantity)]);
            planned.AddRange(parts.Zip(shares, (p, share) => new PlannedLine(line, p.Batch, p.Quantity, share, p.Disposition)));
        }

        return Result<ReturnPlan>.Success(new ReturnPlan(planned, sale.ReturnsTotal));
    }
}
