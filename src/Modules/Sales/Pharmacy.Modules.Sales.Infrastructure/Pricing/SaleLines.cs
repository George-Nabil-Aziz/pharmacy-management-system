using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <summary>A future sale line: the part of a cart line with one price, and the batches it comes from.</summary>
/// <param name="CartLine">Index of the submitted line.</param>
/// <param name="Batches">Empty in a quote for a line that is not in stock.</param>
public sealed record SaleLine(int CartLine, CartItem Item, BatchPart Part, IReadOnlyList<BatchAllocation> Batches)
{
    public string Unit => Part.InPacks ? CartItem.Pack : CartItem.BaseUnit;
}

/// <summary>A cart with its batches and all its money. Quote and sale both come from here, so they cannot differ.</summary>
/// <param name="Amounts">Its lines are in the order of <paramref name="Lines"/>.</param>
public sealed record PricedSale(IReadOnlyList<SaleLine> Lines, PricedCart Amounts)
{
    /// <summary>What to ask the inventory for. The key of a line is its index.</summary>
    public static IReadOnlyList<AllocationLine> ToAllocate(Cart cart)
    {
        ArgumentNullException.ThrowIfNull(cart);
        return [.. cart.Items.Select((item, i) => new AllocationLine($"{i}", item.Medicine.Id, item.QuantityBaseUnits, item.ExplicitBatchId, item.BatchReason))];
    }

    /// <summary>The user may pick another batch than the first to expire.</summary>
    internal static bool MayPickBatch(Actor actor) => actor.Can("inventory.batches.override-fefo");

    /// <summary>A refusal of the stock with the cart lines it is about, so that the POS can mark them.</summary>
    internal static Error Refusal(StockFailure failure, Cart cart)
    {
        var error = failure.ToError();
        var batchId = error.Extensions?.GetValueOrDefault("batchId") as Guid?;
        var lines = error.Code == "INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED" || batchId is not null
            ? cart.Items.Index().Where(i => i.Item.ExplicitBatchId is { } picked && (batchId is null || picked == batchId)).ToList() : [];
        return lines.Count == 0 ? error : error with { FieldErrors = lines.ToDictionary(l => $"lines[{l.Index}].explicitBatchId", _ => new[] { error.Code }) };
    }

    /// <summary>Prices the cart with the prices of the chosen batches. A line without stock keeps the catalog price.</summary>
    public static Result<PricedSale> Create(Cart cart, IReadOnlyList<AllocatedLine> allocated, bool pricesIncludeTax)
    {
        ArgumentNullException.ThrowIfNull(cart);
        var batches = allocated.ToDictionary(l => l.LineKey, l => l.Batches);
        SaleLine[] lines = [.. cart.Items.SelectMany((item, i) =>
        {
            var chosen = batches.GetValueOrDefault($"{i}") ?? [];
            IReadOnlyList<(int, decimal?)> taken = chosen.Count == 0 ? [(item.QuantityBaseUnits, null)] : [.. chosen.Select(b => (b.Quantity, b.SellingPriceOverride))];
            return BatchPricing.Split(item.Unit == CartItem.Pack, item.Medicine.PackSize, item.CatalogPrice, taken)
                .Select(p => new SaleLine(i, item, p, chosen.Count == 0 ? [] : [.. p.Batches.Select(b => chosen[b])]));
        })];
        var priced = PricingCalculator.Calculate(
            [.. lines.GroupBy(l => l.CartLine).Select(g => new CartLine([.. g.Select(l => l.Part.Price)], g.First().Item.Medicine.TaxRatePercent, g.First().Item.Discount))],
            cart.InvoiceDiscount, pricesIncludeTax);
        return priced.IsSuccess ? Result<PricedSale>.Success(new PricedSale(lines, priced.Value!)) : Result<PricedSale>.Failure(priced.Error!);
    }
}

internal static class SaleContexts
{
    public static DispensingContext For(this StockContext context, Actor actor)
        => new(context.OrganizationId, context.BranchId, context.BranchCode, actor.UserId, actor.FullName, actor.CorrelationId, context.At, context.BusinessDate);
}

/// <summary>The refusals of other modules, whose contracts do not know <see cref="Error"/>.</summary>
internal static class ModuleFailures
{
    public static Error ToError(this PatientFailure failure) => new(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind), failure.FieldErrors, failure.Extensions);

    public static Error ToError(this StockFailure failure) => new(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind.ToString()), failure.FieldErrors, failure.Extensions);
}
