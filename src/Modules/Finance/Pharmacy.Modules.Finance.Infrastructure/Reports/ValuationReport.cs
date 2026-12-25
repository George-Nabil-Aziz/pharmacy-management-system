using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>The value of the stock in each class (BR-09-009).</summary>
public sealed record ClassValues(decimal Sellable, decimal DoNotSellWindow, decimal Expired, decimal Quarantined)
{
    internal static readonly string[] Names = [nameof(Sellable), nameof(DoNotSellWindow), nameof(Expired), nameof(Quarantined)];

    internal static ClassValues Of(IReadOnlyCollection<BatchOnHand> batches)
    {
        return new(Value(nameof(Sellable)), Value(nameof(DoNotSellWindow)), Value(nameof(Expired)), Value(nameof(Quarantined)));

        decimal Value(string name) => batches.Where(b => b.Class == name).Sum(b => b.Value) + 0.00m;
    }
}

/// <summary>A batch, a medicine, a category or everything. Only a batch has <see cref="Batch"/>, only the others have <see cref="Classes"/>.</summary>
public sealed record ValuationRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BatchRef? Batch,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MedicineRef? Medicine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CategoryRef? Category,
    long OnHand, long Reserved, decimal Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ClassValues? Classes)
{
    internal static ValuationRow Sum(MedicineRef? medicine, CategoryRef? category, IReadOnlyCollection<BatchOnHand> batches)
        => new(null, medicine, category, batches.Sum(b => (long)b.OnHand), batches.Sum(b => (long)b.Reserved), batches.Sum(b => b.Value) + 0.00m, ClassValues.Of(batches));
}

/// <summary>What the present stock is worth at the cost of its batches (US-09-08).</summary>
public sealed class ValuationReport(ReportRunner reports, IStockOnHand stock, ICatalogQueries catalog)
{
    private const string Batch = "batch";

    private static readonly ReportColumn<ValuationRow>[] Amounts =
    [
        new("onHand", "On hand", "الرصيد", r => r.OnHand),
        new("reserved", "Reserved", "المحجوز", r => r.Reserved),
        new("value", "Value", "القيمة", r => r.Value),
    ];

    private static readonly ReportColumn<ValuationRow>[] ByClass =
    [
        new("sellable", "Sellable", "قابل للبيع", r => r.Classes?.Sellable),
        new("doNotSellWindow", "Too close to expiry to sell", "موقوف بيعه لقرب الانتهاء", r => r.Classes?.DoNotSellWindow),
        new("expired", "Expired", "منتهي الصلاحية", r => r.Classes?.Expired),
        new("quarantined", "Quarantined", "محجور", r => r.Classes?.Quarantined),
    ];

    private static readonly Dictionary<string, ReportDefinition<ValuationRow>> Definitions = new()
    {
        [Batch] = new("valuation-by-batch", false,
        [
            .. Group.MedicineColumns<ValuationRow>(r => r.Medicine),
            new("batchNumber", "Batch", "رقم التشغيلة", r => r.Batch?.BatchNumber),
            new("expiryDate", "Expiry date", "تاريخ الانتهاء", r => r.Batch?.ExpiryDate),
            new("class", "Class", "الحالة", r => r.Batch?.Class),
            new("unitCost", "Unit cost", "تكلفة الوحدة", r => r.Batch?.UnitCost),
            .. Amounts,
        ]),
        [Group.Medicine] = new("valuation-by-medicine", false, [.. Group.MedicineColumns<ValuationRow>(r => r.Medicine), .. Amounts, .. ByClass]),
        [Group.Category] = new("valuation-by-category", false, [.. Group.CategoryColumns<ValuationRow>(r => r.Category), .. Amounts, .. ByClass]),
    };

    /// <param name="groupBy"><c>batch</c> (default), <c>medicine</c> or <c>category</c>.</param>
    /// <param name="stockClass">Only batches of this class; the totals are then theirs.</param>
    public Task<IResult> RunAsync(HttpContext http, Guid branchId, ReportQuery query, string? groupBy, string? stockClass, CancellationToken ct)
    {
        groupBy ??= Batch;
        var errors = new List<(string, string)>();
        if (!Definitions.TryGetValue(groupBy, out var definition)) errors.Add(("groupBy", ReportErrors.InvalidGroupBy));
        if (stockClass is not null && !ClassValues.Names.Contains(stockClass)) errors.Add(("class", "COMMON.VALUE_INVALID"));
        return reports.RunAsync(http, branchId, query, definition ?? Definitions[Batch], errors, async (scope, token) =>
        {
            var batches = (await stock.GetAsync(scope.OrganizationId, scope.BranchId, token)).Where(b => stockClass is null || b.Class == stockClass).ToList();
            var medicines = await catalog.GetMedicinesAsync(scope.OrganizationId, scope.BranchId, [.. batches.Select(b => b.MedicineId).Distinct()], null, token);
            IEnumerable<ValuationRow> rows = groupBy switch
            {
                Batch => batches.Select(b => new ValuationRow(BatchRef.Of(b), MedicineRef.Of(medicines[b.MedicineId]), null, b.OnHand, b.Reserved, b.Value, null)),
                Group.Medicine => batches.GroupBy(b => b.MedicineId).Select(g => ValuationRow.Sum(MedicineRef.Of(medicines[g.Key]), null, [.. g])),
                _ => batches.GroupBy(b => CategoryRef.Of(medicines[b.MedicineId])).Select(g => ValuationRow.Sum(null, g.Key, [.. g])),
            };
            var totals = ValuationRow.Sum(null, null, batches);
            List<TotalLine<ValuationRow>> lines = [new("Total", "الإجمالي", totals)];
            if (groupBy == Batch)
            {
                // Here the classes are no columns, so each has its own subtotal.
                lines.InsertRange(0, ByClass.Select((c, i) => new TotalLine<ValuationRow>(c.En, c.Ar, ValuationRow.Sum(null, null, [.. batches.Where(b => b.Class == ClassValues.Names[i])]))));
            }

            return new ReportResult<ValuationRow>([.. rows.OrderBy(r => r.Medicine?.NameEn ?? r.Category!.NameEn, StringComparer.OrdinalIgnoreCase)], totals, lines);
        }, ct);
    }
}
