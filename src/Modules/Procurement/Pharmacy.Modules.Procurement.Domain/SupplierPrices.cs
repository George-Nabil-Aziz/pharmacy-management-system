using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>A posted receipt line. What was paid is without tax and after the discount.</summary>
/// <param name="PaidPacks">0 when only bonus packs came.</param>
/// <param name="InvoicedPacks">Part of <paramref name="PaidPacks"/> that posted invoices contain, for <paramref name="InvoicedNet"/>.</param>
public sealed record PriceLine(Guid SupplierId, Guid ReceiptId, DateTimeOffset PostedAt, int PaidPacks, int BonusPacks, int PackSize, decimal Net, int InvoicedPacks, decimal InvoicedNet)
{
    /// <summary>The invoice decides what its packs cost; the receipt what the others cost.</summary>
    public decimal Paid => InvoicedPacks == 0 ? Net : InvoicedNet + (Net * (PaidPacks - InvoicedPacks) / PaidPacks);
}

/// <summary>What a medicine costs at one supplier (FR-05-054). Prices are null when every pack was free.</summary>
/// <param name="AveragePackPrice">Weighted with the paid packs, 2 decimals; the prices of single deliveries have 4.</param>
/// <param name="UnitCost">Of one base unit when the free packs are counted too: the figure to compare suppliers with.</param>
/// <param name="BonusRatio">Free packs for each paid pack.</param>
public sealed record SupplierPrice(
    Guid SupplierId, decimal? LastPackPrice, decimal? LowestPackPrice, decimal? HighestPackPrice, decimal? AveragePackPrice, decimal UnitCost, decimal? BonusRatio, int PaidPacks, int BonusPacks, int ReceiptCount, DateTimeOffset LastPostedAt)
{
    /// <summary>One row for each supplier, the cheapest unit first.</summary>
    public static IReadOnlyList<SupplierPrice> Compare(IEnumerable<PriceLine> lines)
        => [.. lines.GroupBy(l => l.SupplierId).Select(g => Of(g.Key, [.. g.OrderBy(l => l.PostedAt)])).OrderBy(p => p.UnitCost).ThenBy(p => p.SupplierId)];

    private static SupplierPrice Of(Guid supplierId, IReadOnlyList<PriceLine> lines)
    {
        var prices = lines.Where(l => l.PaidPacks > 0).Select(l => Money.RoundUnit(l.Paid / l.PaidPacks)).ToList();
        var (cost, paid, bonus) = (lines.Sum(l => l.Paid), lines.Sum(l => l.PaidPacks), lines.Sum(l => l.BonusPacks));
        var units = lines.Sum(l => (long)(l.PaidPacks + l.BonusPacks) * l.PackSize);
        return new SupplierPrice(supplierId, prices.Count > 0 ? prices[^1] : null, prices.Count > 0 ? prices.Min() : null, prices.Count > 0 ? prices.Max() : null,
            paid > 0 ? Money.Of(cost / paid).RoundToDocument().Amount : null, Money.RoundUnit(cost / units), paid > 0 ? Money.RoundUnit((decimal)bonus / paid) : null,
            paid, bonus, lines.Select(l => l.ReceiptId).Distinct().Count(), lines[^1].PostedAt);
    }
}
