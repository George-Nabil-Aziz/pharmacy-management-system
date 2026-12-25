using Microsoft.AspNetCore.Http;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Documents;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reordering;

public sealed record ReorderSettingInput(int? MinQuantity, int? MaxQuantity, bool IsActive = true);

public sealed record ReorderSettingView(MedicineName Medicine, int MinQuantity, int MaxQuantity, bool IsActive, DateTimeOffset UpdatedAt, Guid UpdatedBy, string Etag);

/// <param name="MaxQuantity">Null, like the suggestion, when the level is the default of the catalog.</param>
public sealed record LowStockView(MedicineName Medicine, long Sellable, int MinQuantity, int? MaxQuantity, int? SuggestedQuantity, int? SuggestedPacks, DateTimeOffset? LowStockSince);

/// <summary>Reorder settings of a branch and the list of what to order (US-04-16).</summary>
public sealed class ReorderSettings(Db db, StockContexts contexts, ReorderLevels levels, ICatalogQueries catalog)
{
    private static readonly string[] ImportColumns = ["medicineCode", "minQuantity", "maxQuantity"];

    private sealed record Row(Guid MedicineId, int Min, int Max, bool IsActive, DateTimeOffset UpdatedAt, Guid UpdatedBy, string Etag);

    /// <param name="medicineId">Only the setting of this medicine, to change it with its ETag.</param>
    public async Task<Result<Page<ReorderSettingView>>> ListAsync(Actor actor, Guid branchId, Guid? medicineId, int? page, int? pageSize, CancellationToken ct)
    {
        var paging = Paging.From(page, pageSize);
        if (!paging.IsSuccess)
        {
            return Result<Page<ReorderSettingView>>.Failure(paging.Error!);
        }

        const string OfMedicine = " AND (@m::uuid IS NULL OR medicine_id = @m)";
        List<Row> rows;
        long total;
        await using (var s = await db.OpenAsync(ct))
        {
            total = await s.ScalarAsync<long>("SELECT count(*) FROM inventory.reorder_settings WHERE organization_id = @o AND branch_id = @b" + OfMedicine, ("o", actor.OrganizationId), ("b", branchId), ("m", medicineId));
            rows = await s.QueryAsync(Select + OfMedicine + " ORDER BY updated_at DESC, medicine_id LIMIT @limit OFFSET @offset", Map, ("o", actor.OrganizationId), ("b", branchId), ("m", medicineId), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset));
        }

        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. rows.Select(r => r.MedicineId)], null, ct);
        return Result<Page<ReorderSettingView>>.Success(new Page<ReorderSettingView>([.. rows.Select(r => View(r, medicines[r.MedicineId]))], paging.Value.Number, paging.Value.Size, total));
    }

    /// <summary>Creates the setting, or changes it with the ETag of the existing one.</summary>
    public async Task<Result<ReorderSettingView>> SaveAsync(Actor actor, Guid branchId, Guid medicineId, ReorderSettingInput input, string? ifMatch, CancellationToken ct)
    {
        if (!Reorder.IsValid(input.MinQuantity, input.MaxQuantity))
        {
            return Result<ReorderSettingView>.Failure(Errors.Validation(("minQuantity", "INVENTORY.REORDER_SETTING_INVALID")));
        }

        if (!(await catalog.GetMedicinesAsync(actor.OrganizationId, null, [medicineId], null, ct)).TryGetValue(medicineId, out var medicine))
        {
            return Result<ReorderSettingView>.Failure(InventoryErrors.NotFound);
        }

        return await db.TransactAsync(async s =>
        {
            (string, object?)[] key = [("o", actor.OrganizationId), ("b", branchId), ("m", medicineId)];
            var before = await s.FirstAsync(Select + " AND medicine_id = @m FOR UPDATE", Map, key);
            var refused = before is null ? null : ifMatch is null ? Errors.PreconditionRequired : ifMatch != before.Etag ? Errors.Concurrency : null;

            // Two people creating it at once: the second one is told to look at the first one's values.
            if (refused is null && await s.ExecuteAsync(before is null
                ? "INSERT INTO inventory.reorder_settings (organization_id, branch_id, medicine_id, min_quantity, max_quantity, is_active, updated_at, updated_by) VALUES (@o, @b, @m, @min, @max, @active, now(), @u) ON CONFLICT DO NOTHING"
                : "UPDATE inventory.reorder_settings SET min_quantity = @min, max_quantity = @max, is_active = @active, updated_at = now(), updated_by = @u WHERE organization_id = @o AND branch_id = @b AND medicine_id = @m",
                [.. key, ("min", input.MinQuantity), ("max", input.MaxQuantity), ("active", input.IsActive), ("u", actor.UserId)]) == 0)
            {
                refused = Errors.Concurrency;
            }

            if (refused is not null)
            {
                return Result<ReorderSettingView>.Failure(refused);
            }

            await s.AuditAsync(actor, "INVENTORY.REORDER_SETTING_CHANGED", "Medicine", medicineId, before is null ? null : new { minQuantity = before.Min, maxQuantity = before.Max, before.IsActive },
                new { input.MinQuantity, input.MaxQuantity, input.IsActive }, branchId);
            return Result<ReorderSettingView>.Success(View((await s.FirstAsync(Select + " AND medicine_id = @m", Map, key))!, medicine));
        }, ct);
    }

    /// <summary>Creates or replaces the settings of all medicines in the file; the answer is their number.</summary>
    public async Task<Result<int>> ImportAsync(Actor actor, Guid branchId, HttpRequest request, CancellationToken ct)
    {
        var read = await CsvImport.ReadAsync(request, ImportColumns, [], ct);
        if (!read.IsSuccess)
        {
            return Result<int>.Failure(read.Error!);
        }

        var file = read.Value!;
        var ids = await catalog.FindByCodesAsync(actor.OrganizationId, [.. Enumerable.Range(0, file.Rows.Count).Select(row => file.Text(row, "medicineCode")).Distinct()], ct);
        var rows = new Dictionary<Guid, (int Min, int Max)>();
        for (var row = 0; row < file.Rows.Count; row++)
        {
            var known = ids.TryGetValue(file.Text(row, "medicineCode"), out var id);
            var (min, max) = (file.Whole(row, "minQuantity"), file.Whole(row, "maxQuantity"));
            file.AddIf(!known, row, "medicineCode", "COMMON.NOT_FOUND");
            file.AddIf(!Reorder.IsValid(min, max), row, "minQuantity", "INVENTORY.REORDER_SETTING_INVALID");
            file.AddIf(known && !rows.TryAdd(id, (min ?? 0, max ?? 0)), row, "medicineCode", "COMMON.DUPLICATE");
        }

        if (file.ToError() is { } invalid)
        {
            return Result<int>.Failure(invalid);
        }

        return await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("""
                INSERT INTO inventory.reorder_settings (organization_id, branch_id, medicine_id, min_quantity, max_quantity, updated_at, updated_by)
                SELECT @o, @b, n.medicine, n.min, n.max, now(), @u FROM unnest(@medicines, @mins, @maxs) AS n (medicine, min, max) ORDER BY n.medicine
                ON CONFLICT (organization_id, branch_id, medicine_id) DO UPDATE SET min_quantity = EXCLUDED.min_quantity, max_quantity = EXCLUDED.max_quantity, is_active = true, updated_at = now(), updated_by = EXCLUDED.updated_by
                """, ("o", actor.OrganizationId), ("b", branchId), ("u", actor.UserId), ("medicines", rows.Keys.ToArray()), ("mins", rows.Values.Select(r => r.Min).ToArray()), ("maxs", rows.Values.Select(r => r.Max).ToArray()));
            await s.AuditAsync(actor, "INVENTORY.REORDER_SETTING_CHANGED", "Branch", branchId, after: new { imported = rows.Count }, branchId: branchId);
            return Result<int>.Success(rows.Count);
        }, ct);
    }

    /// <summary>What is low now, with how much to order. The date is known once the background job has seen it.</summary>
    public async Task<IReadOnlyList<LowStockView>> LowStockAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        var current = await levels.ReadAsync(actor.OrganizationId, branchId, ct);
        List<LowStock> low;
        Dictionary<Guid, DateTimeOffset> since;
        await using (var s = await db.OpenAsync(ct))
        {
            low = await ReorderLevels.FindLowAsync(s, context, current);
            since = (await s.QueryAsync("SELECT medicine_id, since FROM inventory.low_stock WHERE organization_id = @o AND branch_id = @b", r => (Id: r.GetGuid(0), Since: r.GetFieldValue<DateTimeOffset>(1)),
                ("o", actor.OrganizationId), ("b", branchId))).ToDictionary(r => r.Id, r => r.Since);
        }

        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. low.Select(l => l.Level.MedicineId)], null, ct);
        return [.. low.Select(l =>
        {
            var medicine = MedicineName.Of(medicines[l.Level.MedicineId]);
            var order = l.Level.Max is { } max ? Reorder.Suggest(max, l.Sellable, medicine.PackSize) : ((int Units, int Packs)?)null;
            return new LowStockView(medicine, l.Sellable, l.Level.Min, l.Level.Max, order?.Units, order?.Packs, since.TryGetValue(medicine.Id, out var at) ? at : null);
        }).OrderBy(l => l.Medicine.TradeNameEn, StringComparer.OrdinalIgnoreCase)];
    }

    private const string Select = "SELECT *, xmin::text AS etag FROM inventory.reorder_settings WHERE organization_id = @o AND branch_id = @b";

    private static Row Map(NpgsqlDataReader r) => new(r.Get<Guid>("medicine_id"), r.Get<int>("min_quantity"), r.Get<int>("max_quantity"), r.Get<bool>("is_active"), r.Get<DateTimeOffset>("updated_at"), r.Get<Guid>("updated_by"), r.ETag());

    private static ReorderSettingView View(Row r, CatalogMedicine medicine) => new(MedicineName.Of(medicine), r.Min, r.Max, r.IsActive, r.UpdatedAt, r.UpdatedBy, r.Etag);
}
