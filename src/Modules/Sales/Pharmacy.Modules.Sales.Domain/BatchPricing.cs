using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Sales.Domain;

/// <summary>The part of a cart line that has one price. It becomes one sale line.</summary>
/// <param name="InPacks">False when it is counted in base units.</param>
/// <param name="Batches">Indexes of its batches.</param>
public sealed record BatchPart(bool InPacks, int QuantityBaseUnits, PricePart Price, IReadOnlyList<int> Batches);

/// <summary>A batch can have its own price, so one cart line can become several sale lines (BR-06-033).</summary>
public static class BatchPricing
{
    /// <summary>
    /// One part per distinct price, in the order of the batches. When the units of a price do not make whole packs, that part
    /// of a pack line is sold in base units, still at the pack price: the share is calculated from the price of the pack and
    /// not from a rounded unit price.
    /// </summary>
    /// <param name="inPacks">The unit of the cart line.</param>
    /// <param name="unitPrice">Catalog price of one pack or one base unit, as the line is sold.</param>
    /// <param name="batches">Base units taken from each batch, and its own price per pack if it has one.</param>
    public static IReadOnlyList<BatchPart> Split(bool inPacks, int packSize, decimal unitPrice, IReadOnlyList<(int Quantity, decimal? PackPrice)> batches)
        => [.. batches
            .Select((b, i) => (Index: i, b.Quantity, Price: b.PackPrice is not { } own ? unitPrice : inPacks ? own : Money.RoundUnit(own / packSize)))
            .GroupBy(b => b.Price)
            .Select(g =>
            {
                var quantity = g.Sum(b => b.Quantity);
                var price = !inPacks ? new PricePart(g.Key, quantity)
                    : quantity % packSize == 0 ? new PricePart(g.Key, quantity / packSize)
                    : new PricePart(g.Key, quantity, packSize);
                return new BatchPart(inPacks && quantity % packSize == 0, quantity, price, [.. g.Select(b => b.Index)]);
            })];
}
