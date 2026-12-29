using System.Data.Common;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <summary>Checks a submitted cart (VR-06-003 to VR-06-009) and reads its medicines with their current prices and tax rates.</summary>
public sealed class CartReader(ICatalogQueries catalog)
{
    private const int MaxLines = 200;
    private const int MaxQuantity = 9_999;
    private const int MaxBaseUnits = 999_999;

    /// <summary>
    /// A line that cannot be sold gives 422 with the code of the first such line; <c>errors</c> names all of them, so that the
    /// POS can mark them. The amounts of the discounts are checked by <see cref="PricingCalculator"/>.
    /// </summary>
    public async Task<Result<Cart>> ReadAsync(
        Actor actor, Guid branchId, IReadOnlyList<CartLineInput?>? lines, DiscountInput? invoiceDiscount, DbTransaction? transaction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (lines is null or [])
        {
            return Result<Cart>.Failure(SalesErrors.EmptySale);
        }

        if (MalformedFields(lines, invoiceDiscount) is { Length: > 0 } malformed)
        {
            return Result<Cart>.Failure(Errors.Validation(malformed));
        }

        if (lines.Select(l => l!.Discount).Append(invoiceDiscount).Any(d => d?.Value > 0) && !actor.Can("sales.discounts.apply"))
        {
            return Result<Cart>.Failure(SalesErrors.DiscountNotPermitted);
        }

        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, [.. lines.Select(l => l!.MedicineId!.Value).Distinct()], transaction, ct);
        var refused = new List<(string Field, Error Error)>();
        var items = new List<CartItem>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i]!;
            var medicine = medicines.GetValueOrDefault(line.MedicineId!.Value);
            if (medicine is not { IsActive: true })
            {
                refused.Add(($"lines[{i}].medicineId", SalesErrors.MedicineNotSellable));
            }
            else if (line.Unit == CartItem.BaseUnit && !medicine.AllowSplitPack)
            {
                refused.Add(($"lines[{i}].unit", SalesErrors.SplitPackNotAllowed));
            }
            else if (line.Quantity is not (>= 1 and <= MaxQuantity) || (line.Unit == CartItem.Pack && (long)line.Quantity * medicine.PackSize > MaxBaseUnits))
            {
                refused.Add(($"lines[{i}].quantity", SalesErrors.InvalidQuantity));
            }
            else
            {
                items.Add(new CartItem(medicine, line.Unit!, line.Quantity.Value, ToDiscount(line.Discount), line.PrescriptionItemId, line.RoundingReason,
                    line.ExplicitBatchId, line.ExplicitBatchId is null ? null : Text.Clean(line.BatchReason)));
            }
        }

        return refused.Count == 0
            ? Result<Cart>.Success(new Cart(items, ToDiscount(invoiceDiscount)))
            : Result<Cart>.Failure(refused[0].Error with { FieldErrors = refused.ToDictionary(r => r.Field, r => new[] { r.Error.Code }) });
    }

    private static (string, string)[] MalformedFields(IReadOnlyList<CartLineInput?> lines, DiscountInput? invoiceDiscount)
    {
        var errors = new List<(string, string)>();
        if (lines.Count > MaxLines) errors.Add(("lines", "COMMON.OUT_OF_RANGE"));
        if (!IsComplete(invoiceDiscount)) errors.Add(("invoiceDiscount", "SALES.DISCOUNT_INVALID"));
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line?.MedicineId is null) errors.Add(($"lines[{i}].medicineId", "COMMON.REQUIRED"));
            if (line?.Unit is not (CartItem.Pack or CartItem.BaseUnit)) errors.Add(($"lines[{i}].unit", "COMMON.VALUE_INVALID"));
            if (line?.RoundingReason is not (null or "PackRounding")) errors.Add(($"lines[{i}].roundingReason", "COMMON.VALUE_INVALID"));
            if (line?.ExplicitBatchId is not null && Text.Clean(line.BatchReason) is not { Length: >= 5 and <= 250 }) errors.Add(($"lines[{i}].batchReason", "SALES.NOTE_INVALID"));
            if (!IsComplete(line?.Discount)) errors.Add(($"lines[{i}].discount", "SALES.DISCOUNT_INVALID"));
        }

        return [.. errors];
    }

    private static bool IsComplete(DiscountInput? discount)
        => discount is null or { Type: nameof(DiscountType.Percent) or nameof(DiscountType.Amount), Value: not null };

    private static Discount? ToDiscount(DiscountInput? discount)
        => discount is null ? null : new Discount(Enum.Parse<DiscountType>(discount.Type!), discount.Value!.Value);
}
