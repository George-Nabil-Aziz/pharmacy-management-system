namespace Pharmacy.Modules.Finance.Domain;

/// <summary>What is known of one business date (SPEC-09 §6.2). Everything else is calculated from these.</summary>
public enum DailyMetric
{
    SaleCount,
    GrossSales,
    Discounts,
    SalesReturns,
    TaxOnSales,
    TaxReversed,
    CogsSold,
    CogsRestocked,
    ReturnLoss,
    WriteOffLoss,
    StocktakeVarianceValue,
    Expenses,
    VoidCount,
    VoidedAmount,
    ReturnCount,
    SupplierPayments,
    Purchases,
    SupplierReturns,
    CashVarianceTotal,
    CashReceived,
    CashRefunded,
    CardReceived,
    CardRefunded,
}

/// <summary>The figures of a business date or of several together.</summary>
public sealed class DailyFigures
{
    public static readonly IReadOnlyList<DailyMetric> Metrics = Enum.GetValues<DailyMetric>();

    public static readonly DailyFigures Empty = new(_ => 0);

    private readonly decimal[] _values;

    public DailyFigures(Func<DailyMetric, decimal> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _values = [.. Metrics.Select(m => value(m) + 0.00m)];
    }

    public decimal this[DailyMetric metric] => _values[(int)metric];

    public int SaleCount => (int)this[DailyMetric.SaleCount];

    public decimal NetSales => Figures.NetSales(this[DailyMetric.GrossSales], this[DailyMetric.Discounts], this[DailyMetric.SalesReturns]);

    public decimal? AverageBasket => Figures.AverageBasket(this[DailyMetric.GrossSales], this[DailyMetric.Discounts], SaleCount);

    public decimal NetTaxCollected => this[DailyMetric.TaxOnSales] - this[DailyMetric.TaxReversed];

    public decimal Cogs => this[DailyMetric.CogsSold] - this[DailyMetric.CogsRestocked];

    public decimal GrossProfit => NetSales - Cogs;

    public decimal? GrossMarginPct => Figures.GrossMarginPct(GrossProfit, NetSales);

    /// <summary>Management information, not net profit (BR-09-001).</summary>
    public decimal ContributionAfterExpenses => GrossProfit - this[DailyMetric.Expenses] - this[DailyMetric.WriteOffLoss] - this[DailyMetric.ReturnLoss] + this[DailyMetric.StocktakeVarianceValue];

    public decimal CashFlowFromSales => this[DailyMetric.CashReceived] + this[DailyMetric.CardReceived] - this[DailyMetric.CashRefunded] - this[DailyMetric.CardRefunded];

    public decimal NetCashFlow => CashFlowFromSales - this[DailyMetric.SupplierPayments] - this[DailyMetric.Expenses];

    public static DailyFigures Sum(IEnumerable<DailyFigures> days)
    {
        var all = days.ToList();
        return new(m => all.Sum(d => d[m]));
    }

    /// <summary>The metrics in which the two differ.</summary>
    public IEnumerable<DailyMetric> DifferencesTo(DailyFigures other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Metrics.Where(m => this[m] != other[m]);
    }
}
