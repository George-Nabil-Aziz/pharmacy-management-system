using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

public sealed record CashierRef(Guid Id, string Name);

/// <summary>What was sold in one group; the totals have no group. All amounts are without tax.</summary>
/// <param name="QuantitySold">Base units, before returns.</param>
/// <param name="QuantityPacks">The same in packs; only of a medicine.</param>
/// <param name="SaleCount">Sales with something of the group; one sale can be in several groups of medicines.</param>
/// <param name="Share">Of the net sales of the period, in percent; null when these are not positive.</param>
public sealed record SalesAnalysisRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MedicineRef? Medicine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CategoryRef? Category,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CashierRef? Cashier,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Hour,
    long QuantitySold, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? QuantityPacks,
    int SaleCount, decimal GrossSales, decimal Discounts, decimal SalesReturns, decimal? Share)
{
    public decimal NetSales { get; } = Figures.NetSales(GrossSales, Discounts, SalesReturns);
}

/// <param name="Method">Null in the totals.</param>
public sealed record PaymentMethodRow([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Method, decimal Received, decimal Refunded)
{
    public decimal Net => Received - Refunded;
}

/// <summary>Sales by medicine, category, cashier, hour or payment method (US-09-04).</summary>
public sealed class SalesAnalysisReport(ReportRunner reports, ISalesReporting sales, ISalesAnalysis analysis, ICatalogQueries catalog) : IReport
{
    private const string Cashier = "cashier";
    private const string Hour = "hourOfDay";
    private const string PaymentMethod = "paymentMethod";

    private static readonly string[] Methods = ["Cash", "Card"];

    private static readonly ReportColumn<SalesAnalysisRow>[] Amounts =
    [
        new("saleCount", "Sales", "عدد الفواتير", r => r.SaleCount),
        new("grossSales", "Gross sales", "إجمالي المبيعات", r => r.GrossSales),
        new("discounts", "Discounts", "الخصومات", r => r.Discounts),
        new("salesReturns", "Returns", "المرتجعات", r => r.SalesReturns),
        new("netSales", "Net sales", "صافي المبيعات", r => r.NetSales),
        new("share", "Share %", "النسبة %", r => r.Share),
    ];

    private static readonly ReportColumn<SalesAnalysisRow> Quantity = new("quantitySold", "Quantity sold (units)", "الكمية المباعة (وحدات)", r => r.QuantitySold);

    private static readonly Dictionary<string, ReportDefinition<SalesAnalysisRow>> Definitions = new()
    {
        [Group.Medicine] = new("sales-by-medicine", true,
            [.. Group.MedicineColumns<SalesAnalysisRow>(r => r.Medicine), Quantity, new("quantityPacks", "Quantity sold (packs)", "الكمية المباعة (عبوات)", r => r.QuantityPacks), .. Amounts]),
        [Group.Category] = new("sales-by-category", true, [.. Group.CategoryColumns<SalesAnalysisRow>(r => r.Category), Quantity, .. Amounts]),
        [Cashier] = new("sales-by-cashier", true, [new("cashierName", "Cashier", "الكاشير", r => r.Cashier?.Name), Quantity, .. Amounts]),
        [Hour] = new("sales-by-hour", true, [new("hour", "Hour", "الساعة", r => r.Hour), Quantity, .. Amounts]),
    };

    private static readonly ReportDefinition<PaymentMethodRow> ByMethod = new("sales-by-payment-method", true,
    [
        new("method", "Payment method", "طريقة الدفع", r => r.Method),
        new("received", "Received", "المحصل", r => r.Received),
        new("refunded", "Refunded", "المردود", r => r.Refunded),
        new("net", "Net received", "صافي المحصل", r => r.Net),
    ]);

    public static ReportInfo About { get; } = new("sales/analysis", "reports.sales.read");

    public ReportInfo Info => About;

    /// <summary><c>groupBy</c>: <c>medicine</c> (default), <c>category</c>, <c>cashier</c>, <c>hourOfDay</c> or <c>paymentMethod</c>, which has other columns.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var groupBy = call.Choice("groupBy", [.. Definitions.Keys, PaymentMethod], ReportErrors.InvalidGroupBy);
        return groupBy == PaymentMethod ? reports.LoadAsync(call, ByMethod, MethodsAsync, ct) : reports.LoadAsync(call, Definitions[groupBy], (scope, token) => GroupsAsync(scope, groupBy, token), ct);
    }

    private async Task<ReportResult<PaymentMethodRow>> MethodsAsync(ReportScope scope, CancellationToken ct)
    {
        var days = await sales.GetDaysAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, ct);
        List<PaymentMethodRow> rows = [.. Methods.Select(m => new PaymentMethodRow(m, Sum(m, p => p.Received), Sum(m, p => p.Refunded)))];
        return new ReportResult<PaymentMethodRow>(rows, new PaymentMethodRow(null, rows.Sum(r => r.Received), rows.Sum(r => r.Refunded)));

        decimal Sum(string method, Func<MethodAmounts, decimal> amount) => days.SelectMany(d => d.Payments).Where(p => p.Method == method).Sum(amount) + 0.00m;
    }

    private async Task<ReportResult<SalesAnalysisRow>> GroupsAsync(ReportScope scope, string groupBy, CancellationToken ct)
    {
        var (o, b, from, to) = (scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To);
        // A sale with two medicines is one sale, so the total is not the sum of the rows.
        var saleCount = (await sales.GetDaysAsync(o, b, from, to, ct)).Sum(d => d.SaleCount);
        List<SalesAnalysisRow> rows;
        switch (groupBy)
        {
            case Cashier:
                rows = [.. (await analysis.GetByCashierAsync(o, b, from, to, ct)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => Row(g) with { Cashier = new CashierRef(g.Key, g.Name!) })];
                break;
            case Hour:
                var hours = (await analysis.GetByHourAsync(o, b, scope.TimeZone, from, to, ct)).ToDictionary(g => g.Key);
                rows = [.. Enumerable.Range(0, 24).Select(h => Row(hours.GetValueOrDefault(h) ?? new SalesGroup<int>(h, null, 0, 0, 0.00m, 0.00m, 0.00m)) with { Hour = h })];
                break;
            default:
                var sold = await analysis.GetByMedicineAsync(o, b, from, to, null, ct);
                var medicines = await catalog.GetMedicinesAsync(o, b, [.. sold.Select(g => g.Key)], null, ct);
                if (groupBy == Group.Medicine)
                {
                    rows = [.. sold.Select(g => Row(g) with { Medicine = MedicineRef.Of(medicines[g.Key]), QuantityPacks = Figures.Packs(g.Quantity, medicines[g.Key].PackSize) })
                        .OrderBy(r => r.Medicine!.NameEn, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Medicine!.Code, StringComparer.Ordinal)];
                }
                else
                {
                    var categories = medicines.Values.Select(CategoryRef.Of).DistinctBy(c => c.Id).ToDictionary(c => c.Id);
                    rows = [.. (await analysis.GetByMedicineAsync(o, b, from, to, medicines.Values.ToDictionary(m => m.Id, m => m.CategoryId), ct))
                        .Select(g => Row(g) with { Category = categories[g.Key] }).OrderBy(r => r.Category!.NameEn, StringComparer.OrdinalIgnoreCase)];
                }

                break;
        }

        var total = new SalesAnalysisRow(null, null, null, null, rows.Sum(r => r.QuantitySold), null, saleCount, rows.Sum(r => r.GrossSales) + 0.00m, rows.Sum(r => r.Discounts) + 0.00m, rows.Sum(r => r.SalesReturns) + 0.00m, null);
        return new ReportResult<SalesAnalysisRow>([.. rows.Select(r => r with { Share = Figures.SharePct(r.NetSales, total.NetSales) })], total with { Share = Figures.SharePct(total.NetSales, total.NetSales) });
    }

    private static SalesAnalysisRow Row<TKey>(SalesGroup<TKey> g) => new(null, null, null, null, g.Quantity, null, g.SaleCount, g.GrossSales, g.Discounts, g.SalesReturns, null);
}
