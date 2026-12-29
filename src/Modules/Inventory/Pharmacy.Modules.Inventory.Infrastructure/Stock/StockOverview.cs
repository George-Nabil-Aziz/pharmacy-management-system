using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Reordering;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stock;

/// <param name="IncludeZero">Also medicines that were never in stock but have a reorder setting and are active.</param>
/// <param name="Sort"><c>name</c> (default), <c>sellable</c>, <c>earliestSellableExpiry</c> or <c>onHandValue</c>, with <c>-</c> in front for descending.</param>
public sealed record StockFilter(string? Search, Guid? CategoryId, bool? LowStock, bool? IncludeZero, bool? NearExpiry, bool? Expired, bool? Quarantined, string? Sort, int? Page, int? PageSize);

/// <summary>Stock of one medicine in one branch, in base units. The value is null, and missing from the response, without <c>reports.inventory.read</c>.</summary>
public sealed record MedicineStockView(
    MedicineName Medicine, long OnHand, long Reserved, long Sellable, long NearExpiry, long Expired, long Quarantined, DateOnly? EarliestSellableExpiry, int? ReorderMin, bool IsLow,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OnHandValue);

/// <summary>Stock overview of a branch, one row per medicine that has ever been in stock (US-04-07).</summary>
public sealed class StockOverview(Db db, StockContexts contexts, ISettingsReader settings, ReorderLevels levels, ICatalogQueries catalog)
{
    /// <summary>Rounded for each batch, as in the valuation.</summary>
    private const string BatchValue = "sum(round(l.on_hand * b.unit_cost, 2))";

    private sealed record Row(Guid MedicineId, long OnHand, long Reserved, long Sellable, long NearExpiry, long Expired, long Quarantined, DateOnly? EarliestExpiry, decimal? Value);

    public async Task<Result<Page<MedicineStockView>>> ListAsync(Actor actor, Guid branchId, StockFilter filter, CancellationToken ct)
    {
        var withCosts = actor.Can(BatchQueries.CostPermission);
        var sort = filter.Sort.Clean() ?? "name";
        var errors = new FieldErrors();
        errors.AddIf(sort.TrimStart('-') is not ("name" or "sellable" or "earliestSellableExpiry" or "onHandValue"), "sort", "COMMON.INVALID_ENUM");
        var paging = Paging.From(filter.Page, filter.PageSize);
        var denied = sort.EndsWith("onHandValue", StringComparison.Ordinal) && !withCosts ? new Error("IDENTITY.PERMISSION_DENIED", "You do not have permission to see values.", ErrorKind.Forbidden) : null;
        if ((errors.ToError() ?? paging.Error ?? denied) is { } refused)
        {
            return Result<Page<MedicineStockView>>.Failure(refused);
        }

        // Adding up the values takes a quarter of the time, so it is done for all medicines only when they are sorted by it.
        var byValue = sort.EndsWith("onHandValue", StringComparison.Ordinal);

        // The catalog finds and orders the names, the inventory adds up the stock; they are joined here, because a module
        // does not read the tables of another one. Both lists have at most one short row per medicine of the pharmacy.
        var named = await catalog.FindIdsAsync(actor.OrganizationId, filter.Search, filter.CategoryId, ct);
        var stock = (await ReadAsync(actor, branchId, byValue, ct)).ToDictionary(r => r.MedicineId);
        var reorder = await levels.ReadAsync(actor.OrganizationId, branchId, ct);
        bool IsLow(Row r) => reorder.TryGetValue(r.MedicineId, out var level) && r.Sellable < level.Min;
        if (filter.IncludeZero == true)
        {
            foreach (var level in reorder.Values.Where(l => l.Max is not null && !stock.ContainsKey(l.MedicineId)))
            {
                stock.Add(level.MedicineId, new Row(level.MedicineId, 0, 0, 0, 0, 0, 0, null, 0));
            }
        }

        var rows = named.Where(stock.ContainsKey).Select(id => stock[id])
            .Where(r => (filter.LowStock != true || IsLow(r)) && (filter.NearExpiry != true || r.NearExpiry > 0) && (filter.Expired != true || r.Expired > 0) && (filter.Quarantined != true || r.Quarantined > 0)).ToList();
        IEnumerable<Row> sorted = sort switch
        {
            "-name" => rows.AsEnumerable().Reverse(),
            "sellable" => rows.OrderBy(r => r.Sellable),
            "-sellable" => rows.OrderByDescending(r => r.Sellable),
            "earliestSellableExpiry" => rows.OrderBy(r => r.EarliestExpiry ?? DateOnly.MaxValue),
            "-earliestSellableExpiry" => rows.OrderByDescending(r => r.EarliestExpiry ?? DateOnly.MinValue),
            "onHandValue" => rows.OrderBy(r => r.Value),
            "-onHandValue" => rows.OrderByDescending(r => r.Value),
            _ => rows,
        };

        var page = sorted.Skip(paging.Value!.Offset).Take(paging.Value.Size).ToList();
        var values = withCosts && !byValue ? await ReadValuesAsync(actor, branchId, [.. page.Select(r => r.MedicineId)], ct) : [];
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. page.Select(r => r.MedicineId)], null, ct);
        return Result<Page<MedicineStockView>>.Success(new Page<MedicineStockView>(
            [.. page.Select(r => new MedicineStockView(MedicineName.Of(medicines[r.MedicineId]), r.OnHand, r.Reserved, r.Sellable, r.NearExpiry, r.Expired, r.Quarantined, r.EarliestExpiry, reorder.GetValueOrDefault(r.MedicineId)?.Min, IsLow(r),
                withCosts ? r.Value ?? values.GetValueOrDefault(r.MedicineId) : null))], paging.Value.Number, paging.Value.Size, rows.Count));
    }

    private async Task<List<Row>> ReadAsync(Actor actor, Guid branchId, bool withValue, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        var nearDays = await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, actor.OrganizationId, branchId, ct);
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync($"""
            SELECT b.medicine_id, sum(l.on_hand), sum(l.reserved),
                COALESCE(sum(l.on_hand - l.reserved) FILTER (WHERE {InventoryAllocation.IsSellable}), 0),
                COALESCE(sum(l.on_hand) FILTER (WHERE b.quarantined_at IS NULL AND b.expiry_date > @today AND b.expiry_date <= @near), 0),
                COALESCE(sum(l.on_hand) FILTER (WHERE b.quarantined_at IS NULL AND b.expiry_date <= @today), 0),
                COALESCE(sum(l.on_hand) FILTER (WHERE b.quarantined_at IS NOT NULL), 0),
                min(b.expiry_date) FILTER (WHERE {InventoryAllocation.IsSellable}) AS earliest,
                {(withValue ? BatchValue : "NULL::numeric")} AS value
            FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            WHERE b.organization_id = @o AND b.branch_id = @b GROUP BY b.medicine_id
            """, r => new Row(r.GetGuid(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.Get<DateOnly?>("earliest"), r.Get<decimal?>("value")),
            ("o", actor.OrganizationId), ("b", branchId), ("today", context.BusinessDate), ("through", context.DoNotSellThrough), ("near", context.BusinessDate.AddDays(nearDays)));
    }

    /// <summary>What the stock of these medicines cost.</summary>
    private async Task<Dictionary<Guid, decimal>> ReadValuesAsync(Actor actor, Guid branchId, Guid[] medicineIds, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return (await s.QueryAsync($"""
            SELECT b.medicine_id, {BatchValue} FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            WHERE b.organization_id = @o AND b.branch_id = @b AND b.medicine_id = ANY(@ids) AND l.on_hand > 0 GROUP BY b.medicine_id
            """, r => (Id: r.GetGuid(0), Value: r.GetDecimal(1)), ("o", actor.OrganizationId), ("b", branchId), ("ids", medicineIds))).ToDictionary(v => v.Id, v => v.Value);
    }
}
