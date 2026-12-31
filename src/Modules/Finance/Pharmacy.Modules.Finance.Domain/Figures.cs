namespace Pharmacy.Modules.Finance.Domain;

/// <summary>The derived figures of SPEC-09 §6.2. They are calculated here and nowhere else.</summary>
public static class Figures
{
    public static decimal NetSales(decimal grossSales, decimal discounts, decimal salesReturns) => grossSales - discounts - salesReturns;

    /// <summary>Null without a sale.</summary>
    public static decimal? AverageBasket(decimal grossSales, decimal discounts, int saleCount) => saleCount == 0 ? null : Round((grossSales - discounts) / saleCount);

    /// <summary>In percent, or null without positive net sales (BR-09-007): of negative ones a loss would look like a profit.</summary>
    public static decimal? GrossMarginPct(decimal grossProfit, decimal netSales) => netSales <= 0 ? null : Round(grossProfit * 100 / netSales);

    /// <summary>In percent, or null when the whole is not positive.</summary>
    public static decimal? SharePct(decimal part, decimal whole) => whole <= 0 ? null : Round(part * 100 / whole);

    public static decimal Packs(long baseUnits, int packSize) => Round((decimal)baseUnits / packSize);

    /// <summary>What a quantity brings at the price of a pack, as sales calculate it: from the pack price and not from a rounded unit price.</summary>
    public static decimal RetailValue(int baseUnits, decimal packPrice, int packSize) => Round(packPrice * baseUnits / packSize);

    /// <summary>What a number of units cost.</summary>
    public static decimal Cost(int baseUnits, decimal unitCost) => Round(baseUnits * unitCost);

    public static decimal PerDay(long baseUnits, int days) => Round((decimal)baseUnits / days);

    // Adding 0.00 gives the result 2 decimals also when it is a whole number.
    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero) + 0.00m;
}
