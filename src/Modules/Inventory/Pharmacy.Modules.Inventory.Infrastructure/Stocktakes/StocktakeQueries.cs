using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stocktakes;

public sealed record StocktakeFilter(string? Status, int? Page, int? PageSize);

/// <param name="Search">Start of a word of the medicine, its code or barcode, or the start of the batch number.</param>
/// <param name="State">See <see cref="StocktakeQueries.LineStates"/>.</param>
public sealed record StocktakeLineFilter(string? Search, string? State, int? Page, int? PageSize);

/// <summary>Reads stocktakes. Only approvers get what the system expects (US-04-24-AC1).</summary>
public sealed class StocktakeQueries(Db db, ICatalogQueries catalog)
{
    internal const string ApprovePermission = "inventory.stocktakes.approve";
    internal const string Different = "Different";

    /// <summary><c>Open</c>: not counted yet; <c>Returned</c>: to count again; <c>Different</c>: with a difference, only for approvers.</summary>
    public static IReadOnlyList<string> LineStates { get; } = ["Open", "Counted", "Excluded", "Returned", Different];

    public async Task<Result<Page<StocktakeView>>> ListAsync(Actor actor, Guid branchId, StocktakeFilter filter, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.AddIf(filter.Status is not null && !StocktakeStatus.All.Contains(filter.Status), "status", "COMMON.INVALID_ENUM");
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.ToError() ?? paging.Error) is { } invalid)
        {
            return Result<Page<StocktakeView>>.Failure(invalid);
        }

        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("u", actor.UserId), ("status", filter.Status), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset)];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM inventory.stocktakes WHERE organization_id = @o AND branch_id = @b AND (@status::text IS NULL OR status = @status)", parameters);
        return Result<Page<StocktakeView>>.Success(new Page<StocktakeView>(
            await s.QueryAsync(StocktakeView.Select + " AND (@status::text IS NULL OR s.status = @status) ORDER BY s.created_at DESC, s.id DESC LIMIT @limit OFFSET @offset", StocktakeView.Map, parameters),
            paging.Value.Number, paging.Value.Size, total));
    }

    public async Task<Result<StocktakeView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await ReadAsync(s, actor, branchId, id) is { } stocktake ? Result<StocktakeView>.Success(stocktake) : Result<StocktakeView>.Failure(InventoryErrors.NotFound);
    }

    /// <summary>One stocktake with its scope and, for approvers, its totals. Also in the transaction that changed it.</summary>
    internal async Task<StocktakeView?> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("u", actor.UserId), ("id", id)];
        if (await s.FirstAsync(StocktakeView.Select + " AND s.id = @id", StocktakeView.Map, parameters) is not { } stocktake)
        {
            return null;
        }

        var scope = await s.QueryAsync("SELECT medicine_id, category_id FROM inventory.stocktake_scopes WHERE organization_id = @o AND stocktake_id = @id",
            r => (Medicine: r.Get<Guid?>("medicine_id"), Category: r.Get<Guid?>("category_id")), parameters);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. scope.Select(l => l.Medicine).OfType<Guid>()], s.Transaction, s.Ct);
        var totals = !actor.Can(ApprovePermission) || stocktake.LineCount == stocktake.OpenCount ? null : await s.FirstAsync($"""
            SELECT (count(*) FILTER (WHERE difference <> 0))::integer, COALESCE(sum(difference_value) FILTER (WHERE difference_value > 0), 0), COALESCE(sum(difference_value) FILTER (WHERE difference_value < 0), 0),
                (count(*) FILTER (WHERE difference > 0 AND cost IS NULL))::integer
            FROM ({StocktakeLines.Source}) t
            """, r => new StocktakeTotals(r.GetInt32(0), r.GetDecimal(1), r.GetDecimal(2), r.GetInt32(3)), parameters);
        return stocktake with
        {
            Medicines = [.. medicines.Values.Select(MedicineName.Of).OrderBy(m => m.TradeNameEn, StringComparer.OrdinalIgnoreCase)],
            CategoryIds = [.. scope.Select(l => l.Category).OfType<Guid>()],
            Totals = totals,
        };
    }

    public async Task<Result<Page<StocktakeLineView>>> LinesAsync(Actor actor, Guid branchId, Guid id, StocktakeLineFilter filter, CancellationToken ct)
    {
        var approver = actor.Can(ApprovePermission);
        var errors = new FieldErrors();
        errors.AddIf(filter.State is not null && !LineStates.Contains(filter.State), "state", "COMMON.INVALID_ENUM");
        var paging = Paging.From(filter.Page, filter.PageSize);
        // Which lines differ would tell a counter that the count is not what the system has.
        var denied = filter.State == Different && !approver ? InventoryErrors.DifferencesNotPermitted : null;
        if ((errors.ToError() ?? paging.Error ?? denied) is { } invalid)
        {
            return Result<Page<StocktakeLineView>>.Failure(invalid);
        }

        var search = filter.Search.Clean();
        var named = search is null ? null : (await catalog.FindIdsAsync(actor.OrganizationId, search, null, ct)).ToArray();
        await using var s = await db.OpenAsync(ct);
        return await ReadAsync(s, actor, branchId, id) is { } stocktake
            ? Result<Page<StocktakeLineView>>.Success(await LinesAsync(s, actor, stocktake, search, named, filter.State, null, paging.Value!))
            : Result<Page<StocktakeLineView>>.Failure(InventoryErrors.NotFound);
    }

    /// <summary>One line after it was changed.</summary>
    internal async Task<StocktakeLineView> LineAsync(DbSession s, Actor actor, Guid branchId, Guid id, Guid lineId)
        => (await LinesAsync(s, actor, (await ReadAsync(s, actor, branchId, id))!, null, null, null, lineId, Paging.From(1, 1).Value!)).Items.Single();

    private async Task<Page<StocktakeLineView>> LinesAsync(DbSession s, Actor actor, StocktakeView stocktake, string? search, Guid[]? named, string? state, Guid? lineId, Paging paging)
    {
        const string Where = """
             WHERE (@line::uuid IS NULL OR t.id = @line)
               AND (@named::uuid[] IS NULL OR t.medicine_id = ANY(@named) OR t.number LIKE @number)
               AND CASE @state::text WHEN 'Open' THEN t.counted_quantity IS NULL AND t.exclude_reason IS NULL WHEN 'Counted' THEN t.counted_quantity IS NOT NULL WHEN 'Excluded' THEN t.exclude_reason IS NOT NULL
                   WHEN 'Returned' THEN @round > 1 AND t.round = @round WHEN 'Different' THEN t.difference <> 0 ELSE true END
            """;
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("id", stocktake.Id), ("line", lineId), ("named", named), ("number", search is null ? null : Texts.StartsWithPattern(BatchFormat.NormalizeNumber(search))),
            ("state", state), ("round", stocktake.Round), ("limit", paging.Size), ("offset", paging.Offset),
        ];
        var total = lineId is not null ? 1 : await s.ScalarAsync<long>($"SELECT count(*) FROM ({StocktakeLines.Source}) t{Where}", parameters);
        var approver = actor.Can(ApprovePermission);
        var rows = await s.QueryAsync($"""
            SELECT t.*, EXISTS (SELECT 1 FROM inventory.stocktake_lines o LEFT JOIN inventory.batches b ON b.id = o.batch_id WHERE o.stocktake_id = t.stocktake_id AND o.medicine_id = t.medicine_id AND o.id <> t.id
                AND COALESCE(b.batch_number, o.batch_number) = t.number AND COALESCE(b.expiry_date, o.expiry_date) = t.expiry) AS shares_label
            FROM ({StocktakeLines.Source}) t{Where} ORDER BY t.line_no LIMIT @limit OFFSET @offset
            """, r => (Medicine: r.Get<Guid>("medicine_id"), View: new StocktakeLineView
        {
            Id = r.Get<Guid>("id"),
            Medicine = null!, // set below, because the names come from the catalog
            BatchNumber = r.Get<string>("number")!,
            ExpiryDate = r.Get<DateOnly>("expiry"),
            IsFound = r.Get<bool>("is_found"),
            SharesLabel = r.Get<bool>("shares_label"),
            IsOpen = stocktake.Status == StocktakeStatus.Counting && r.Get<int>("round") == stocktake.Round,
            IsReturned = stocktake.Status == StocktakeStatus.Counting && stocktake.Round > 1 && r.Get<int>("round") == stocktake.Round,
            CountedQuantity = r.Get<int?>("counted_quantity"),
            CountedAt = r.Get<DateTimeOffset?>("counted_at"),
            CountedBy = r.Get<Guid?>("counted_by"),
            ExcludeReason = r.Get<string>("exclude_reason"),
            ExcludeNote = r.Get<string>("exclude_note"),
            BatchId = approver ? r.Get<Guid?>("batch_id") : null,
            SnapshotOnHand = approver ? r.Get<int>("snapshot_on_hand") : null,
            Expected = approver ? r.Get<int?>("due") : null,
            Variance = approver ? r.Get<int?>("difference") : null,
            VarianceValue = approver ? r.Get<decimal?>("difference_value") : null,
            UnitCost = approver ? r.Get<decimal?>("cost") : null,
        }), parameters);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. rows.Select(r => r.Medicine).Distinct()], s.Transaction, s.Ct);
        return new Page<StocktakeLineView>([.. rows.Select(r => r.View with { Medicine = MedicineName.Of(medicines[r.Medicine]) })], paging.Number, paging.Size, total);
    }
}
