using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Procurement.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>What was bought from a supplier, of a medicine or category, or on a day; the totals have none of the four. The amounts are the cost of the goods without tax.</summary>
/// <param name="ReceivedQuantity">Base units, with free ones.</param>
/// <param name="Reversals">Receipts that were taken back, on the day of the reversal; positive.</param>
/// <param name="SupplierReturns">Goods sent back; positive.</param>
public sealed record PurchaseRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SupplierRef? Supplier,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MedicineRef? Medicine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CategoryRef? Category,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? BusinessDate,
    long ReceivedQuantity, decimal Receipts, decimal Reversals, decimal SupplierReturns)
{
    public decimal NetPurchases => Receipts - Reversals - SupplierReturns;

    internal static PurchaseRow Sum(IEnumerable<PurchaseDay> days)
    {
        var of = days.ToList();
        return new(null, null, null, null, of.Sum(d => d.ReceivedQuantity), of.Sum(d => d.Received) + 0.00m, of.Sum(d => d.Reversed) + 0.00m, of.Sum(d => d.Returned) + 0.00m);
    }
}

/// <summary>Goods received, taken back and returned to suppliers (US-09-12).</summary>
public sealed class PurchaseReport(ReportRunner reports, IPurchaseReporting purchases, ICatalogQueries catalog) : IReport
{
    private const string Supplier = "supplier";
    private const string Day = "day";

    private static readonly ReportColumn<PurchaseRow>[] Amounts =
    [
        new("receivedQuantity", "Received (units)", "المستلم (وحدات)", r => r.ReceivedQuantity),
        new("receipts", "Received", "قيمة المستلم", r => r.Receipts),
        new("reversals", "Reversed receipts", "استلام معكوس", r => r.Reversals),
        new("supplierReturns", "Returned to suppliers", "مرتجع للموردين", r => r.SupplierReturns),
        new("netPurchases", "Net purchases", "صافي المشتريات", r => r.NetPurchases),
    ];

    private static readonly Dictionary<string, ReportDefinition<PurchaseRow>> Definitions = new()
    {
        [Supplier] = new("purchases-by-supplier", true,
        [
            new("supplierCode", "Supplier code", "كود المورد", r => r.Supplier?.Code),
            new("supplierNameAr", "Supplier in Arabic", "المورد", r => r.Supplier?.NameAr),
            new("supplierNameEn", "Supplier", "المورد بالإنجليزية", r => r.Supplier?.NameEn),
            .. Amounts,
        ]),
        [Group.Medicine] = new("purchases-by-medicine", true, [.. Group.MedicineColumns<PurchaseRow>(r => r.Medicine), .. Amounts]),
        [Group.Category] = new("purchases-by-category", true, [.. Group.CategoryColumns<PurchaseRow>(r => r.Category), .. Amounts]),
        [Day] = new("purchases-by-day", true, [new("businessDate", "Business date", "تاريخ العمل", r => r.BusinessDate), .. Amounts]),
    };

    public static ReportInfo About { get; } = new("purchases", "reports.finance.read");

    public ReportInfo Info => About;

    /// <summary><c>groupBy</c>: <c>supplier</c> (default), <c>medicine</c>, <c>category</c> or <c>day</c>.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var groupBy = call.Choice("groupBy", Definitions.Keys, ReportErrors.InvalidGroupBy);
        return reports.LoadAsync(call, Definitions[groupBy], async (scope, token) =>
        {
            var days = await purchases.GetPurchasesAsync(scope.OrganizationId, scope.BranchId, scope.TimeZone, scope.Period.From, scope.Period.To, token);
            IEnumerable<PurchaseRow> rows;
            if (groupBy == Supplier)
            {
                rows = days.GroupBy(d => new SupplierRef(d.SupplierId, d.SupplierCode, d.SupplierNameAr, d.SupplierNameEn)).Select(g => PurchaseRow.Sum(g) with { Supplier = g.Key })
                    .OrderBy(r => r.Supplier!.NameAr ?? r.Supplier.NameEn, StringComparer.Ordinal);
            }
            else if (groupBy == Day)
            {
                var byDate = days.ToLookup(d => d.BusinessDate);
                rows = scope.Period.Dates.Select(date => PurchaseRow.Sum(byDate[date]) with { BusinessDate = date });
            }
            else
            {
                var medicines = await catalog.GetMedicinesAsync(scope.OrganizationId, scope.BranchId, [.. days.Select(d => d.MedicineId).Distinct()], null, token);
                rows = groupBy == Group.Medicine
                    ? days.GroupBy(d => d.MedicineId).Select(g => PurchaseRow.Sum(g) with { Medicine = MedicineRef.Of(medicines[g.Key]) }).OrderBy(r => r.Medicine!.NameEn, StringComparer.OrdinalIgnoreCase)
                    : days.GroupBy(d => CategoryRef.Of(medicines[d.MedicineId])).Select(g => PurchaseRow.Sum(g) with { Category = g.Key }).OrderBy(r => r.Category!.NameEn, StringComparer.OrdinalIgnoreCase);
            }

            return new ReportResult<PurchaseRow>([.. rows], PurchaseRow.Sum(days));
        }, ct);
    }
}
