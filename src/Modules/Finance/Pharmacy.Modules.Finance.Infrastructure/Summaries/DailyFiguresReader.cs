using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Expenses;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Summaries;

public sealed record FiguresBranch(Guid OrganizationId, Guid BranchId, string TimeZone);

/// <param name="LedgerCogs">What the stock ledger says about the cost of sales, voids and restocked returns, with the sign of <see cref="DailyFigures.Cogs"/> (RC-05).</param>
public sealed record CalculatedDay(DailyFigures Figures, decimal LedgerCogs);

/// <summary>
/// Calculates the figures of business dates from the documents, with the queries that the reports use. Days without any document are missing.
/// </summary>
public sealed class DailyFiguresReader(ISalesReporting sales, ISalesAnalysis analysis, IStockHistory stock, IPurchaseReporting purchases, ExpenseEntries expenses)
{
    public async Task<IReadOnlyDictionary<DateOnly, CalculatedDay>> CalculateAsync(FiguresBranch branch, DateOnly from, DateOnly to, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var (o, b) = (branch.OrganizationId, branch.BranchId);
        var values = new Dictionary<DateOnly, decimal[]>();
        var ledger = new Dictionary<DateOnly, decimal>();
        void Add(DateOnly date, DailyMetric metric, decimal amount)
        {
            if (!values.TryGetValue(date, out var day))
            {
                values[date] = day = new decimal[DailyFigures.Metrics.Count];
            }

            day[(int)metric] += amount;
        }

        foreach (var d in await sales.GetDaysAsync(o, b, from, to, ct))
        {
            Add(d.BusinessDate, DailyMetric.SaleCount, d.SaleCount);
            Add(d.BusinessDate, DailyMetric.GrossSales, d.GrossSales);
            Add(d.BusinessDate, DailyMetric.Discounts, d.Discounts);
            Add(d.BusinessDate, DailyMetric.SalesReturns, d.SalesReturns);
            Add(d.BusinessDate, DailyMetric.TaxOnSales, d.TaxOnSales);
            Add(d.BusinessDate, DailyMetric.TaxReversed, d.TaxReversed);
            Add(d.BusinessDate, DailyMetric.VoidCount, d.VoidCount);
            Add(d.BusinessDate, DailyMetric.VoidedAmount, d.VoidedAmount);
            Add(d.BusinessDate, DailyMetric.ReturnCount, d.ReturnCount);
            foreach (var p in d.Payments)
            {
                Add(d.BusinessDate, p.Method == "Cash" ? DailyMetric.CashReceived : DailyMetric.CardReceived, p.Received);
                Add(d.BusinessDate, p.Method == "Cash" ? DailyMetric.CashRefunded : DailyMetric.CardRefunded, p.Refunded);
            }
        }

        foreach (var (date, amounts) in await sales.GetAmountsByDayAsync(o, b, from, to, ct))
        {
            Add(date, DailyMetric.CogsSold, amounts.CogsSold);
            Add(date, DailyMetric.CogsRestocked, amounts.CogsRestocked);
        }

        foreach (var d in await analysis.GetDiscardedAsync(o, b, from, to, ct))
        {
            Add(d.BusinessDate, DailyMetric.ReturnLoss, d.Cost);
        }

        foreach (var s in await sales.GetClosedCashSessionsAsync(o, b, branch.TimeZone, from, to, ct))
        {
            Add(s.BusinessDate, DailyMetric.CashVarianceTotal, s.Variance);
        }

        foreach (var m in await stock.GetDaysAsync(o, b, from, to, ct))
        {
            switch (m.Type)
            {
                case LossTypes.WriteOffDamaged or LossTypes.WriteOffExpired:
                    Add(m.BusinessDate, DailyMetric.WriteOffLoss, -m.Value);
                    break;
                case LossTypes.StocktakeVariance:
                    Add(m.BusinessDate, DailyMetric.StocktakeVarianceValue, m.Value);
                    break;
                case "Sale" or "SaleVoid" or "SalesReturn":
                    ledger[m.BusinessDate] = ledger.GetValueOrDefault(m.BusinessDate) - m.Value;
                    break;
            }
        }

        foreach (var p in await purchases.GetPurchasesAsync(o, b, branch.TimeZone, from, to, ct))
        {
            Add(p.BusinessDate, DailyMetric.Purchases, p.Received - p.Reversed);
            Add(p.BusinessDate, DailyMetric.SupplierReturns, p.Returned);
        }

        foreach (var p in await purchases.GetPaymentsAsync(o, b, from, to, ct))
        {
            Add(p.BusinessDate, DailyMetric.SupplierPayments, p.Amount);
        }

        foreach (var e in await expenses.GetAsync(o, b, from, to, ct))
        {
            Add(e.BusinessDate, DailyMetric.Expenses, e.Amount);
        }

        return values.Keys.Union(ledger.Keys).ToDictionary(d => d, d => new CalculatedDay(values.TryGetValue(d, out var v) ? new DailyFigures(m => v[(int)m]) : DailyFigures.Empty, ledger.GetValueOrDefault(d)));
    }

    /// <summary>The business dates whose figures may have changed since this moment.</summary>
    public async Task<IReadOnlySet<DateOnly>> ChangedAsync(FiguresBranch branch, DateTimeOffset since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var (o, b, tz) = (branch.OrganizationId, branch.BranchId, branch.TimeZone);
        return (await analysis.GetChangedDatesAsync(o, b, tz, since, ct)).Concat(await stock.GetChangedDatesAsync(o, b, tz, since, ct))
            .Concat(await purchases.GetChangedDatesAsync(o, b, tz, since, ct)).Concat(await expenses.GetChangedDatesAsync(o, b, since, ct)).ToHashSet();
    }
}

/// <summary>The movements of the stock ledger that are losses (FR-09-029).</summary>
internal static class LossTypes
{
    public const string WriteOffDamaged = "WriteOffDamaged";
    public const string WriteOffExpired = "WriteOffExpired";

    /// <summary>Signed: a stocktake can also find more than expected.</summary>
    public const string StocktakeVariance = "StocktakeVariance";

    /// <summary>Not a movement: the goods of a return that was thrown away never came back into the stock.</summary>
    public const string DiscardedReturn = "DiscardedReturn";
}
