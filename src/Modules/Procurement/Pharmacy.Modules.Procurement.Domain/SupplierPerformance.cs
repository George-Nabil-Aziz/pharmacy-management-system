namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>Rates of the supplier figures (FR-05-053).</summary>
public static class SupplierPerformance
{
    /// <summary>In percent with 1 decimal; null when there is nothing to compare with.</summary>
    public static decimal? Percent(decimal part, decimal whole) => whole == 0 ? null : decimal.Round(part * 100 / whole, 1, MidpointRounding.AwayFromZero);
}
