using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Catalog.Domain;

/// <summary>Selling price of a pack, with an optional explicit price for one base unit (tablet, ampoule...).</summary>
public sealed record PackPrice(decimal Pack, decimal? BaseUnit)
{
    private const decimal Maximum = 1_000_000m;

    public bool IsPackPriceValid => Pack is > 0 and <= Maximum && decimal.Round(Pack, 4) == Pack;

    /// <summary>A base-unit price is optional, never above the pack price, and only for packs that may be split.</summary>
    public bool IsBaseUnitPriceValid(bool allowSplitPack)
        => BaseUnit is not { } unit || (allowSplitPack && unit > 0 && unit <= Pack && decimal.Round(unit, 4) == unit);

    public bool IsLargeChangeFrom(decimal currentPack, int thresholdPercent) => Math.Abs(Pack - currentPack) * 100 > currentPack * thresholdPercent;

    /// <summary>
    /// Price of one base unit: explicit, or the pack price divided by the pack size with 4 decimals (BR-03-007,
    /// FR-06-011). Null when the pack may not be split.
    /// </summary>
    public decimal? UnitPrice(int packSize, bool allowSplitPack)
        => allowSplitPack ? BaseUnit ?? Money.RoundUnit(Pack / packSize) : null;
}
