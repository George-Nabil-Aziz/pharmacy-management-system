using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;

/// <summary>Business refusals of returns to suppliers (SPEC-05 §12).</summary>
internal static class SupplierReturnErrors
{
    public static readonly Error NotFound = new("COMMON.NOT_FOUND", "The supplier return was not found.", ErrorKind.NotFound);
    public static readonly Error MedicineNotFound = new("COMMON.NOT_FOUND", "A medicine was not found.", ErrorKind.NotFound);
    public static readonly Error NotDraft = new("PROCUREMENT.RETURN_NOT_DRAFT", "The supplier return is not a draft any more.", ErrorKind.Conflict);

    /// <summary>The rule of write-offs (BR-04-014, BR-G-28): controlled medicines leave the stock only when two people agree.</summary>
    public static readonly Error SecondPersonRequired
        = new("PROCUREMENT.RETURN_SECOND_PERSON_REQUIRED", "This return contains controlled medicines, so somebody who did not write it has to post it.", ErrorKind.Forbidden);

    public static readonly Error NoLines = new("PROCUREMENT.RETURN_NO_LINES", "The supplier return has no lines.", ErrorKind.Unprocessable,
        new Dictionary<string, string[]> { ["lines"] = ["PROCUREMENT.RETURN_NO_LINES"] });

    /// <summary>The answer to a draft whose stock was refused, with the lines it is about.</summary>
    public static Error Of(ReservationResult refused, IReadOnlyList<SupplierReturnRequest> lines)
    {
        var failure = refused.Failure!;
        if (failure.Code == "INVENTORY.BATCH_NOT_SELLABLE")
        {
            var batchId = (Guid)failure.Extensions!["batchId"]!;
            const string mismatch = "PROCUREMENT.RETURN_BATCH_SUPPLIER_MISMATCH";
            return new Error(mismatch, "This batch did not come from this supplier.", ErrorKind.Unprocessable,
                lines.Index().Where(l => l.Item.BatchId == batchId).ToDictionary(l => $"lines[{l.Index}].batchId", string[] (_) => [mismatch]), failure.Extensions);
        }

        // 422 and not the 409 of a sale (US-05-16-AC2): the user has to change the quantity.
        return refused.Shortages.Count > 0
            ? new Error(failure.Code, failure.Message, ErrorKind.Unprocessable, refused.Shortages.ToDictionary(s => $"lines[{s.LineKey}].quantity", string[] (_) => [failure.Code]), failure.Extensions)
            : Of(failure);
    }

    public static Error Of(StockFailure failure) => new(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind.ToString()), failure.FieldErrors, failure.Extensions);
}
