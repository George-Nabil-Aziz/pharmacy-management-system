using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Stock;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Batches;

/// <param name="BatchNumber">Start of the batch number.</param>
public sealed record BatchFilter(Guid? MedicineId, string? Status, DateOnly? ExpiryFrom, DateOnly? ExpiryTo, string? BatchNumber, Guid? SupplierId, bool? OnlyWithStock, int? Page, int? PageSize);

/// <summary>Where stock of a batch goes when its label is corrected, and at which price it is sold there.</summary>
/// <param name="Exists">False when the correction creates the batch, which then keeps the price.</param>
/// <param name="CurrentPrice">The own pack price of the batch that is corrected, or null.</param>
/// <param name="TargetPrice">The own pack price of the batch that exists, or null.</param>
public sealed record ReclassificationTarget(bool Exists, decimal? CurrentPrice, decimal? TargetPrice);

/// <summary>Batch list and detail of a branch (US-04-01).</summary>
public sealed class BatchQueries(Db db, StockContexts contexts, ISettingsReader settings, ICatalogQueries catalog, DocumentNumbers numbers)
{
    internal const string CostPermission = "reports.inventory.read";

    private const string From = """
         FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
         WHERE b.organization_id = @o AND b.branch_id = @b
           AND (@medicine::uuid IS NULL OR b.medicine_id = @medicine)
           AND (@status::text IS NULL OR b.status = @status)
           AND (@from::date IS NULL OR b.expiry_date >= @from)
           AND (@to::date IS NULL OR b.expiry_date <= @to)
           AND (@number::text IS NULL OR b.batch_number LIKE @number)
           AND (@supplier::uuid IS NULL OR b.supplier_id = @supplier)
           AND (NOT @withStock OR l.on_hand > 0)
        """;

    public async Task<Result<Page<BatchView>>> ListAsync(Actor actor, Guid branchId, BatchFilter filter, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.AddIf(filter.Status is not null && !BatchStatus.All.Contains(filter.Status), "status", "COMMON.INVALID_ENUM");
        errors.AddIf(filter.ExpiryFrom > filter.ExpiryTo, "expiryFrom", "COMMON.OUT_OF_RANGE");
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.ToError() ?? paging.Error) is { } invalid)
        {
            return Result<Page<BatchView>>.Failure(invalid);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("medicine", filter.MedicineId), ("status", filter.Status), ("from", filter.ExpiryFrom), ("to", filter.ExpiryTo),
            ("number", BatchFormat.NormalizeNumber(filter.BatchNumber) is { Length: > 0 } number ? Texts.StartsWithPattern(number) : null),
            ("supplier", filter.SupplierId), ("withStock", filter.OnlyWithStock ?? false), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        long total;
        List<(Guid Id, Guid MedicineId)> ids;
        await using (var s = await db.OpenAsync(ct))
        {
            total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
            ids = await s.QueryAsync("SELECT b.id, b.medicine_id" + From + " ORDER BY b.expiry_date, b.created_at, b.id LIMIT @limit OFFSET @offset", r => (r.GetGuid(0), r.GetGuid(1)), parameters);
        }

        var items = await ReadAsync(actor, context, [.. ids.Select(i => i.Id)], [.. ids.Select(i => i.MedicineId)], ct);
        return Result<Page<BatchView>>.Success(new Page<BatchView>(items, paging.Value.Number, paging.Value.Size, total));
    }

    /// <summary>What has expired or expires within the near-expiry threshold and is still in stock, the most urgent first (US-04-15).</summary>
    public async Task<Result<Page<BatchView>>> NearExpiryAsync(Actor actor, Guid branchId, Guid? medicineId, int? page, int? pageSize, CancellationToken ct)
    {
        var days = await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, actor.OrganizationId, branchId, ct);
        var until = (await contexts.CreateAsync(actor, branchId, ct)).BusinessDate.AddDays(days);
        return await ListAsync(actor, branchId, new BatchFilter(medicineId, null, null, until, null, null, true, page, pageSize), ct);
    }

    /// <summary>One batch with its last 20 movements and the documents that hold a part of it.</summary>
    public async Task<Result<BatchView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        Guid? medicineId;
        List<MovementView> movements;
        List<BatchReservation> reservations;
        await using (var s = await db.OpenAsync(ct))
        {
            medicineId = await s.ScalarAsync<Guid?>("SELECT medicine_id FROM inventory.batches WHERE organization_id = @o AND branch_id = @b AND id = @id", ("o", actor.OrganizationId), ("b", branchId), ("id", id));
            movements = await s.QueryAsync(MovementView.Select + " AND m.batch_id = @id ORDER BY m.batch_sequence DESC LIMIT 20", r => MovementView.Map(r, actor.Can(CostPermission)),
                ("o", actor.OrganizationId), ("b", branchId), ("id", id));
            reservations = await s.QueryAsync("SELECT document_type, document_id, quantity FROM inventory.stock_reservations WHERE organization_id = @o AND branch_id = @b AND batch_id = @id ORDER BY document_id",
                r => new BatchReservation(r.GetString(0), r.GetGuid(1), r.GetInt32(2)), ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        }

        return medicineId is null
            ? Result<BatchView>.Failure(InventoryErrors.NotFound)
            : Result<BatchView>.Success((await ReadAsync(actor, context, [id], [medicineId.Value], ct)).Single() with { Movements = await numbers.AddAsync(actor.OrganizationId, movements, ct), Reservations = reservations });
    }

    /// <summary>
    /// The batch that gets the stock when this one is reclassified, so the user learns before the submission that it is sold at
    /// another price there (FR-04-038). What is left out stays as it is. The same batch as the posting finds: also cost and supplier are equal.
    /// </summary>
    public async Task<Result<ReclassificationTarget>> ReclassificationTargetAsync(Actor actor, Guid branchId, Guid id, string? batchNumber, string? expiry, CancellationToken ct)
    {
        var expiryDate = BatchFormat.ParseExpiry(expiry);
        if (expiry.Clean() is not null && expiryDate is null)
        {
            return Result<ReclassificationTarget>.Failure(Errors.Validation(("expiry", "INVENTORY.EXPIRY_DATE_INVALID")));
        }

        await using var s = await db.OpenAsync(ct);
        var target = await s.FirstAsync("""
            SELECT t.id, b.selling_price_override AS current_price, t.selling_price_override AS target_price
            FROM inventory.batches b LEFT JOIN inventory.batches t ON t.organization_id = b.organization_id AND t.branch_id = b.branch_id AND t.medicine_id = b.medicine_id AND t.id <> b.id
                AND t.batch_number = COALESCE(@number, b.batch_number) AND t.expiry_date = COALESCE(@expiry, b.expiry_date) AND t.unit_cost = b.unit_cost AND t.supplier_id IS NOT DISTINCT FROM b.supplier_id
            WHERE b.organization_id = @o AND b.branch_id = @b AND b.id = @id
            """, r => new ReclassificationTarget(r.Get<Guid?>("id") is not null, r.Get<decimal?>("current_price"), r.Get<decimal?>("target_price")),
            ("number", batchNumber.Clean() is { } typed ? BatchFormat.NormalizeNumber(typed) : null), ("expiry", expiryDate), ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return target is null ? Result<ReclassificationTarget>.Failure(InventoryErrors.NotFound) : Result<ReclassificationTarget>.Success(target);
    }

    private async Task<List<BatchView>> ReadAsync(Actor actor, StockContext context, Guid[] ids, Guid[] medicineIds, CancellationToken ct)
    {
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. medicineIds.Distinct()], null, ct);
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync($"SELECT {BatchView.Columns} FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id WHERE b.organization_id = @o AND b.id = ANY(@ids) ORDER BY b.expiry_date, b.created_at, b.id",
            r => BatchView.Map(r, context, actor.Can(CostPermission), m => MedicineName.Of(medicines[m])), ("o", actor.OrganizationId), ("ids", ids));
    }
}
