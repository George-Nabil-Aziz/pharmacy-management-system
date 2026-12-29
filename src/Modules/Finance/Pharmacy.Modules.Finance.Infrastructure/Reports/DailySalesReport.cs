using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>Sales of one business date, or of all of them in the totals. The amounts are without tax; payments and refunds contain it.</summary>
/// <param name="BusinessDate">Null in the totals.</param>
/// <param name="NetTaxCollected">Tax of the sales minus tax of the returns.</param>
/// <param name="VoidedAmount">For control only: voided sales are in no other figure.</param>
public sealed record DailySalesRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? BusinessDate,
    int SaleCount, decimal GrossSales, decimal Discounts, decimal SalesReturns, decimal NetTaxCollected, IReadOnlyList<MethodAmounts> Payments, int VoidCount, decimal VoidedAmount)
{
    public decimal NetSales { get; } = Figures.NetSales(GrossSales, Discounts, SalesReturns);

    public decimal? AverageBasket { get; } = Figures.AverageBasket(GrossSales, Discounts, SaleCount);

    internal decimal Received(string method) => Payments.Where(p => p.Method == method).Sum(p => p.Received) + 0.00m;

    internal decimal Refunded(string method) => Payments.Where(p => p.Method == method).Sum(p => p.Refunded) + 0.00m;
}

/// <summary>Sales for each business date (US-09-03).</summary>
public sealed class DailySalesReport(ReportRunner reports, ISalesReporting sales) : IReport
{
    private const string Cash = "Cash";
    private const string Card = "Card";

    private static readonly ReportDefinition<DailySalesRow> Definition = new("sales-daily", true,
    [
        new("businessDate", "Business date", "تاريخ العمل", r => r.BusinessDate),
        new("saleCount", "Sales", "عدد الفواتير", r => r.SaleCount),
        new("grossSales", "Gross sales", "إجمالي المبيعات", r => r.GrossSales),
        new("discounts", "Discounts", "الخصومات", r => r.Discounts),
        new("salesReturns", "Returns", "المرتجعات", r => r.SalesReturns),
        new("netSales", "Net sales", "صافي المبيعات", r => r.NetSales),
        new("netTaxCollected", "Net tax collected", "صافي الضريبة المحصلة", r => r.NetTaxCollected),
        new("cashReceived", "Cash received", "المحصل نقدًا", r => r.Received(Cash)),
        new("cashRefunded", "Cash refunded", "المردود نقدًا", r => r.Refunded(Cash)),
        new("cardReceived", "Card received", "المحصل بالبطاقة", r => r.Received(Card)),
        new("cardRefunded", "Card refunded", "المردود بالبطاقة", r => r.Refunded(Card)),
        new("averageBasket", "Average basket", "متوسط الفاتورة", r => r.AverageBasket),
        new("voidCount", "Voided sales", "فواتير ملغاة", r => r.VoidCount),
        new("voidedAmount", "Voided amount", "قيمة الملغى", r => r.VoidedAmount),
    ]);

    public static ReportInfo About { get; } = new("sales/daily", "reports.sales.read");

    public ReportInfo Info => About;

    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct) => reports.LoadAsync(call, Definition, LoadAsync, ct);

    private async Task<ReportResult<DailySalesRow>> LoadAsync(ReportScope scope, CancellationToken ct)
    {
        var days = (await sales.GetDaysAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, ct)).ToDictionary(d => d.BusinessDate);
        List<DailySalesRow> rows = [.. scope.Period.Dates.Select(date => days.TryGetValue(date, out var d)
            ? new DailySalesRow(date, d.SaleCount, d.GrossSales, d.Discounts, d.SalesReturns, d.TaxOnSales - d.TaxReversed, d.Payments, d.VoidCount, d.VoidedAmount)
            : new DailySalesRow(date, 0, 0.00m, 0.00m, 0.00m, 0.00m, [new(Cash, 0.00m, 0.00m), new(Card, 0.00m, 0.00m)], 0, 0.00m))];
        return new ReportResult<DailySalesRow>(rows, new DailySalesRow(null, rows.Sum(r => r.SaleCount), rows.Sum(r => r.GrossSales), rows.Sum(r => r.Discounts), rows.Sum(r => r.SalesReturns),
            rows.Sum(r => r.NetTaxCollected), [new(Cash, rows.Sum(r => r.Received(Cash)), rows.Sum(r => r.Refunded(Cash))), new(Card, rows.Sum(r => r.Received(Card)), rows.Sum(r => r.Refunded(Card)))],
            rows.Sum(r => r.VoidCount), rows.Sum(r => r.VoidedAmount)));
    }
}
