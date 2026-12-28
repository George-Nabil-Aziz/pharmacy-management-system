using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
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

/// <summary>What the stock is worth at the cost of its batches, now (US-09-08) or at the end of a day in the past (US-09-09).</summary>
public sealed class ValuationReport(ReportRunner reports, IStockOnHand stock, IStockHistory history, ICatalogQueries catalog, TimeProvider clock) : IReport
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

    public static ReportInfo About { get; } = new("inventory/valuation", "reports.inventory.read");

    public ReportInfo Info => About;

    /// <summary><c>groupBy</c>: <c>batch</c> (default), <c>medicine</c> or <c>category</c>. <c>class</c>: only batches of this class; the totals are then theirs.
    /// <c>asOf</c>: a day in the past, for which only <c>Expired</c> and the rest are known (OD-09-04), and nothing was reserved.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var groupBy = call.Choice("groupBy", Definitions.Keys, ReportErrors.InvalidGroupBy);
        var stockClass = call.Text("class") is null ? null : call.Choice("class", ClassValues.Names);
        var past = call.Text("asOf") is not null && call.Date("asOf") is { } asOf && asOf < Today(call) ? asOf : (DateOnly?)null;
        if (past is not null && stockClass is "DoNotSellWindow" or "Quarantined")
        {
            call.Errors.Add(("class", ReportErrors.ClassNotKnown));
        }

        var definition = call.Text("asOf") is null ? Definitions[groupBy] : Definitions[groupBy] with { OfOneDay = true };
        return reports.LoadAsync(call, definition, async (scope, token) =>
        {
            var batches = (past is { } date ? await history.GetAsOfAsync(scope.OrganizationId, scope.BranchId, date, token) : await stock.GetAsync(scope.OrganizationId, scope.BranchId, token)).Where(b => stockClass is null || b.Class == stockClass).ToList();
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

    private DateOnly Today(ReportCall call) => new BusinessCalendar(clock).BusinessDateNow(call.Actor.Branches.First(b => b.Id == call.BranchId).TimeZone);
}
