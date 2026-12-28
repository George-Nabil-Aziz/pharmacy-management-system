using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="DocumentType"><c>WriteOff</c>, <c>SalesReturn</c> or the document of a stocktake.</param>
public sealed record LossRef(DateOnly BusinessDate, string BatchNumber, decimal UnitCost, string DocumentType, Guid DocumentId, string? DocumentNumber);

/// <summary>Goods that were lost, or everything of one kind (without <paramref name="Loss"/>).</summary>
/// <param name="Type"><c>WriteOffDamaged</c>, <c>WriteOffExpired</c>, <c>DiscardedReturn</c> or <c>StocktakeVariance</c>; null in the total.</param>
/// <param name="Quantity">Positive when goods are missing. Only a stocktake can find more than expected, which is negative like its value.</param>
public sealed record LossRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MedicineRef? Medicine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LossRef? Loss,
    long Quantity, decimal CostValue);

/// <summary>What was lost and what it had cost: write-offs, returns that were thrown away and differences of stocktakes (US-09-11).</summary>
public sealed class LossReport(ReportRunner reports, IStockHistory stock, ISalesAnalysis sales, ICatalogQueries catalog) : IReport
{
    internal static readonly string[] Types = [LossTypes.WriteOffDamaged, LossTypes.WriteOffExpired, LossTypes.DiscardedReturn, LossTypes.StocktakeVariance];

    private static readonly Dictionary<string, (string En, string Ar)> Names = new()
    {
        [LossTypes.WriteOffDamaged] = ("Damaged", "تالف"), [LossTypes.WriteOffExpired] = ("Expired", "منتهي الصلاحية"), [LossTypes.DiscardedReturn] = ("Discarded returns", "مرتجعات أُعدمت"),
        [LossTypes.StocktakeVariance] = ("Stocktake differences", "فروق الجرد"),
    };

    private static readonly ReportDefinition<LossRow> Definition = new("stock-losses", true,
    [
        new("businessDate", "Date", "التاريخ", r => r.Loss?.BusinessDate),
        new("type", "Kind", "النوع", r => r.Type),
        .. Group.MedicineColumns<LossRow>(r => r.Medicine),
        new("batchNumber", "Batch", "رقم التشغيلة", r => r.Loss?.BatchNumber),
        new("documentNumber", "Document", "المستند", r => r.Loss?.DocumentNumber),
        new("quantity", "Quantity (units)", "الكمية (وحدات)", r => r.Quantity),
        new("unitCost", "Unit cost", "تكلفة الوحدة", r => r.Loss?.UnitCost),
        new("costValue", "Cost value", "القيمة بالتكلفة", r => r.CostValue),
    ]);

    public static ReportInfo About { get; } = new("inventory/losses", "reports.finance.read");

    public ReportInfo Info => About;

    /// <summary><c>type</c>: only losses of this kind; the totals are then theirs.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var type = call.Text("type") is null ? null : call.Choice("type", Types);
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var (o, b, from, to) = (scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To);
            var losses = (await stock.GetMovementsAsync(o, b, from, to, [LossTypes.WriteOffDamaged, LossTypes.WriteOffExpired, LossTypes.StocktakeVariance], token))
                .Select(m => (m.Type, m.MedicineId, Loss: new LossRef(m.BusinessDate, m.BatchNumber, m.UnitCost, m.DocumentType, m.DocumentId, m.DocumentNumber), Quantity: -(long)m.Quantity, Cost: -m.Value))
                .Concat((await sales.GetDiscardedAsync(o, b, from, to, token))
                    .Select(d => (Type: LossTypes.DiscardedReturn, d.MedicineId, Loss: new LossRef(d.BusinessDate, d.BatchNumber, d.UnitCost, "SalesReturn", d.ReturnId, d.ReturnNumber), Quantity: (long)d.Quantity, d.Cost)))
                .Where(l => type is null || l.Type == type).OrderBy(l => l.Loss.BusinessDate).ToList();
            var medicines = await catalog.GetMedicinesAsync(o, b, [.. losses.Select(l => l.MedicineId).Distinct()], null, token);
            List<LossRow> rows = [.. losses.Select(l => new LossRow(l.Type, MedicineRef.Of(medicines[l.MedicineId]), l.Loss, l.Quantity, l.Cost))];
            List<LossRow> byType = [.. Types.Where(t => type is null || t == type).Select(t => Sum(t, rows.Where(r => r.Type == t)))];
            var total = Sum(null, rows);
            return new ReportResult<LossRow>(rows, new { total.Quantity, total.CostValue, types = byType },
                [.. byType.Select(t => new TotalLine<LossRow>(Names[t.Type!].En, Names[t.Type!].Ar, t with { Type = null })), new("Total", "الإجمالي", total)]);
        }, ct);

        static LossRow Sum(string? type, IEnumerable<LossRow> rows)
        {
            var of = rows.ToList();
            return new LossRow(type, null, null, of.Sum(r => r.Quantity), of.Sum(r => r.CostValue) + 0.00m);
        }
    }
}
