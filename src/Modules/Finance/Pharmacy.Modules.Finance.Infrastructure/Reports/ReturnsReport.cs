using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="ApprovedByName">Null when no second person was needed.</param>
public sealed record ReturnRef(
    Guid Id, string Number, DateOnly BusinessDate, Guid SaleId, string InvoiceNumber, DateOnly SaleBusinessDate, string Reason, string CompletedByName, string? ApprovedByName);

public sealed record ReturnItem(MedicineRef Medicine, string BatchNumber, int Quantity, decimal ReturnAmount, decimal TaxReversed, string Disposition);

/// <summary>A completed return, or all of them. The return amount is without tax, the refunds contain it.</summary>
/// <param name="PendingInspection">Part of the return amount whose goods wait for the inspection; the other two are what became of the rest.</param>
/// <param name="ReturnRatePct">Only in the totals: the returns in percent of the sales after discounts; null without sales.</param>
public sealed record ReturnRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReturnRef? Return,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ReturnItem>? Items,
    long Quantity, decimal ReturnAmount, decimal TaxReversed, decimal CashRefunded, decimal CardRefunded, decimal PendingInspection, decimal Restocked, decimal Discarded,
    decimal? ReturnRatePct);

/// <summary>What customers brought back (US-09-06). Returns that wait for an approval or were rejected are not in it. It has no costs.</summary>
public sealed class ReturnsReport(ReportRunner reports, ISalesReporting sales, ISalesAnalysis analysis, ICatalogQueries catalog) : IReport
{
    internal static readonly string[] Dispositions = ["PendingInspection", "Restocked", "Discarded"];

    private static readonly ReportDefinition<ReturnRow> Definition = new("returns", true,
    [
        new("returnNumber", "Return", "رقم المرتجع", r => r.Return?.Number),
        new("businessDate", "Date", "التاريخ", r => r.Return?.BusinessDate),
        new("invoiceNumber", "Sale", "رقم الفاتورة", r => r.Return?.InvoiceNumber),
        new("saleBusinessDate", "Date of the sale", "تاريخ البيع", r => r.Return?.SaleBusinessDate),
        new("reason", "Reason", "السبب", r => r.Return?.Reason),
        new("completedByName", "Refunded by", "رد المبلغ", r => r.Return?.CompletedByName),
        new("approvedByName", "Approved by", "وافق عليه", r => r.Return?.ApprovedByName),
        new("quantity", "Quantity (units)", "الكمية (وحدات)", r => r.Quantity),
        new("returnAmount", "Return amount", "قيمة المرتجع", r => r.ReturnAmount),
        new("taxReversed", "Tax reversed", "الضريبة المردودة", r => r.TaxReversed),
        new("cashRefunded", "Cash refunded", "المردود نقدًا", r => r.CashRefunded),
        new("cardRefunded", "Card refunded", "المردود بالبطاقة", r => r.CardRefunded),
        new("pendingInspection", "Waiting for inspection", "في انتظار الفحص", r => r.PendingInspection),
        new("restocked", "Restocked", "أعيد للمخزون", r => r.Restocked),
        new("discarded", "Discarded", "أُعدم", r => r.Discarded),
        new("returnRatePct", "Return rate %", "نسبة المرتجعات %", r => r.ReturnRatePct),
    ]);

    public static ReportInfo About { get; } = new("sales/returns", "reports.sales.read");

    public ReportInfo Info => About;

    /// <summary><c>disposition</c>: only returns with an item in this state; the totals are then theirs.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var disposition = call.Text("disposition") is null ? null : call.Choice("disposition", Dispositions);
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var (o, b, from, to) = (scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To);
            var returns = (await analysis.GetReturnsAsync(o, b, from, to, token)).Where(r => disposition is null || r.Items.Any(i => i.Disposition == disposition)).ToList();
            var medicines = await catalog.GetMedicinesAsync(o, b, [.. returns.SelectMany(r => r.Items).Select(i => i.MedicineId).Distinct()], null, token);
            List<ReturnRow> rows = [.. returns.Select(r => new ReturnRow(
                new ReturnRef(r.Id, r.Number, r.BusinessDate, r.SaleId, r.InvoiceNumber, r.SaleBusinessDate, r.Reason, r.CompletedByName, r.ApprovedByName),
                [.. r.Items.Select(i => new ReturnItem(MedicineRef.Of(medicines[i.MedicineId]), i.BatchNumber, i.Quantity, i.Amount, i.Tax, i.Disposition))],
                r.Items.Sum(i => (long)i.Quantity), r.Items.Sum(i => i.Amount), r.Items.Sum(i => i.Tax), Refunded(r, "Cash"), Refunded(r, "Card"),
                Of(r, Dispositions[0]), Of(r, Dispositions[1]), Of(r, Dispositions[2]), null))];
            var sold = (await sales.GetDaysAsync(o, b, from, to, token)).Sum(d => d.GrossSales - d.Discounts);
            var amount = Sum(r => r.ReturnAmount);
            return new ReportResult<ReturnRow>(rows, new ReturnRow(null, null, rows.Sum(r => r.Quantity), amount, Sum(r => r.TaxReversed), Sum(r => r.CashRefunded), Sum(r => r.CardRefunded),
                Sum(r => r.PendingInspection), Sum(r => r.Restocked), Sum(r => r.Discarded), Figures.SharePct(amount, sold)));

            decimal Sum(Func<ReturnRow, decimal> value) => rows.Sum(value) + 0.00m;
        }, ct);

        static decimal Of(CompletedReturn r, string disposition) => r.Items.Where(i => i.Disposition == disposition).Sum(i => i.Amount) + 0.00m;
        static decimal Refunded(CompletedReturn r, string method) => r.Refunds.Where(p => p.Method == method).Sum(p => p.Refunded) + 0.00m;
    }
}
