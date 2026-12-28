using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stocktakes;

/// <summary>Either a quantity or the reason why the line is not counted.</summary>
/// <param name="CountedQuantity">Base units on the shelf.</param>
/// <param name="CountedAt">When it was counted, for counts that are typed from paper; default: now.</param>
/// <param name="ExcludeReason">See <see cref="StocktakeExclusion"/>.</param>
public sealed record CountInput(int? CountedQuantity, DateTimeOffset? CountedAt, string? ExcludeReason, string? ExcludeNote);

/// <param name="Expiry">A date or a month such as <c>09/2027</c>.</param>
/// <param name="UnitCost">Only from approvers; default: the last purchase cost.</param>
public sealed record FoundBatchInput(Guid? MedicineId, string? BatchNumber, string? Expiry, int? CountedQuantity, decimal? UnitCost);

public sealed record UnitCostInput(decimal? UnitCost);

/// <summary>Records what people count (US-04-24). It touches no balance, so it never delays a sale.</summary>
public sealed class StocktakeCounting(Db db, StockContexts contexts, ICatalogQueries catalog, StocktakeQueries queries, TimeProvider clock, IDomainEventPublisher events)
{
    private const string CountEvent = "INVENTORY.STOCKTAKE_COUNT_CHANGED";
    private const int MaxNamed = 50;

    /// <summary>The clock of another computer may be a little ahead (VR-04-018).</summary>
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

    private sealed record Line(
        Guid MedicineId, Guid? BatchId, string? BatchNumber, DateOnly? ExpiryDate, int Round, DateTimeOffset SnapshotAt, int? CountedQuantity, DateTimeOffset? CountedAt, Guid? CountedBy, string? ExcludeReason, decimal? UnitCost);

    /// <summary>What the system has of a batch at this moment.</summary>
    private sealed record Match(Guid BatchId, DateOnly ExpiryDate, int OnHand, long Sequence, Guid? StocktakeId);

    /// <summary>Counts a line again and again until the stocktake is submitted; the last one wins, and the audit log keeps the one before.</summary>
    public async Task<Result<StocktakeLineView>> CountAsync(Actor actor, Guid branchId, Guid id, Guid lineId, CountInput input, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (input.ExcludeReason is null)
        {
            errors.AddIf(input.CountedQuantity is not (>= 0 and <= BatchStock.MaxQuantity), "countedQuantity", "INVENTORY.INVALID_QUANTITY");
            errors.AddIf(input.CountedAt > clock.GetUtcNow() + Tolerance, "countedAt", InventoryErrors.CountedAtInvalid);
        }
        else
        {
            errors.AddIf(!StocktakeExclusion.All.Contains(input.ExcludeReason), "excludeReason", "COMMON.INVALID_ENUM");
            errors.AddIf(input.CountedQuantity is not null, "countedQuantity", "COMMON.VALUE_INVALID");
            errors.AddIf(input.ExcludeNote.Clean()?.Length > 500, "excludeNote", "COMMON.MAX_LENGTH");
            errors.AddIf(input.ExcludeReason == StocktakeExclusion.Other && input.ExcludeNote.Clean() is not { Length: >= 10 }, "excludeNote", "INVENTORY.REASON_REQUIRED");
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<StocktakeLineView>.Failure(invalid);
        }

        return await OpenBatchAsync(() => db.TransactAsync(async s =>
        {
            var head = await StocktakeService.LockAsync(s, actor, branchId, id, exclusive: false);
            var line = head is null ? null : await LockLineAsync(s, actor, id, lineId);
            if ((line is null ? InventoryErrors.NotFound : head!.Status != StocktakeStatus.Counting || line.Round != head.Round ? InventoryErrors.InvalidTransition(head.Status) : null) is { } refused)
            {
                return Result<StocktakeLineView>.Failure(refused);
            }

            // The batch may have come into the system since it was found, with a delivery for example. The count then starts from there.
            Match? match = null;
            if (line!.BatchId is null && input.ExcludeReason is null)
            {
                var matched = await MatchAsync(s, actor, branchId, id, line.MedicineId, line.BatchNumber!, line.ExpiryDate!.Value);
                if (!matched.IsSuccess)
                {
                    return Result<StocktakeLineView>.Failure(matched.Error!);
                }

                match = matched.Value;
            }

            var now = clock.GetUtcNow();
            var at = match is not null || input.CountedAt is null || input.CountedAt > now ? now : input.CountedAt.Value;
            if (input.ExcludeReason is null && at < line.SnapshotAt)
            {
                return Result<StocktakeLineView>.Failure(Errors.Validation(("countedAt", InventoryErrors.CountedAtInvalid)));
            }

            var medicine = (await catalog.GetMedicinesAsync(actor.OrganizationId, null, [line.MedicineId], s.Transaction, s.Ct))[line.MedicineId];
            var isCounted = input.ExcludeReason is null;
            await s.ExecuteAsync("""
                UPDATE inventory.stocktake_lines SET counted_quantity = @quantity, counted_at = @at, counted_by = @by, exclude_reason = @reason, exclude_note = @note, pack_size = @packSize,
                    batch_id = COALESCE(batch_id, @batch), snapshot_on_hand = COALESCE(@onHand, snapshot_on_hand), snapshot_sequence = COALESCE(@sequence, snapshot_sequence), snapshot_at = COALESCE(@snapshotAt, snapshot_at),
                    edited_by = CASE WHEN @u = ANY(edited_by) THEN edited_by ELSE edited_by || @u END
                WHERE organization_id = @o AND id = @line
                """, ("quantity", input.CountedQuantity), ("at", isCounted ? at.UtcDateTime : null), ("by", isCounted ? actor.UserId : null), ("reason", input.ExcludeReason), ("note", isCounted ? null : input.ExcludeNote.Clean()),
                ("packSize", medicine.PackSize), ("batch", match?.BatchId), ("onHand", match?.OnHand), ("sequence", match?.Sequence), ("snapshotAt", match is null ? null : now.UtcDateTime), ("u", actor.UserId),
                ("o", actor.OrganizationId), ("line", lineId));
            if (line.CountedQuantity is not null || line.ExcludeReason is not null)
            {
                await s.AuditAsync(actor, CountEvent, StocktakeService.DocumentType, id, new { line.CountedQuantity, line.CountedAt, line.CountedBy, line.ExcludeReason },
                    new { lineId, input.CountedQuantity, countedAt = isCounted ? at : (DateTimeOffset?)null, countedBy = isCounted ? actor.UserId : (Guid?)null, input.ExcludeReason }, branchId);
            }

            return Result<StocktakeLineView>.Success(await queries.LineAsync(s, actor, branchId, id, lineId));
        }, ct));
    }

    /// <summary>
    /// Adds a batch that is on the shelf and not in the list, counted now. When the system knows it, its present quantity is the
    /// snapshot of the line; otherwise the approval creates it.
    /// </summary>
    public async Task<Result<StocktakeLineView>> AddAsync(Actor actor, Guid branchId, Guid id, FoundBatchInput input, CancellationToken ct)
    {
        var approver = actor.Can(StocktakeQueries.ApprovePermission);
        if (input.UnitCost is not null && !approver)
        {
            return Result<StocktakeLineView>.Failure(InventoryErrors.CostNotPermitted);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        var (number, expiry) = (BatchFormat.NormalizeNumber(input.BatchNumber), BatchFormat.ParseExpiry(input.Expiry));
        var medicine = input.MedicineId is { } medicineId ? (await catalog.GetMedicinesAsync(actor.OrganizationId, null, [medicineId], null, ct)).GetValueOrDefault(medicineId) : null;
        var errors = new FieldErrors();
        errors.AddIf(input.MedicineId is null, "medicineId", "COMMON.REQUIRED");
        errors.AddIf(input.MedicineId is not null && medicine is null, "medicineId", "COMMON.NOT_FOUND");
        errors.Batch("", number, expiry, input.UnitCost ?? 0, context, allowExpired: true);
        errors.AddIf(input.CountedQuantity is not (>= 0 and <= BatchStock.MaxQuantity), "countedQuantity", "INVENTORY.INVALID_QUANTITY");

        return await OpenBatchAsync(() => db.TransactAsync(async s =>
        {
            // Exclusive, because two new lines at once would get the same number.
            var head = await StocktakeService.LockAsync(s, actor, branchId, id);
            if ((head is null ? InventoryErrors.NotFound : errors.ToError() ?? (head.Status != StocktakeStatus.Counting ? InventoryErrors.InvalidTransition(head.Status) : null)) is { } refused)
            {
                return Result<StocktakeLineView>.Failure(refused);
            }

            var matched = await MatchAsync(s, actor, branchId, id, medicine!.Id, number, expiry!.Value);
            if (!matched.IsSuccess)
            {
                return Result<StocktakeLineView>.Failure(matched.Error!);
            }

            var match = matched.Value;
            if (match is null)
            {
                if (!medicine.IsActive)
                {
                    return Result<StocktakeLineView>.Failure(InventoryErrors.MedicineInactive(medicine.Id));
                }

                if (await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id AND medicine_id = @m AND batch_number = @number AND batch_id IS NULL)",
                    ("o", actor.OrganizationId), ("id", id), ("m", medicine.Id), ("number", number)))
                {
                    return Result<StocktakeLineView>.Failure(InventoryErrors.StocktakeLineExists);
                }
            }

            var (lineId, now) = (Guid.CreateVersion7(), clock.GetUtcNow());
            await s.ExecuteAsync("""
                INSERT INTO inventory.stocktake_lines (id, organization_id, branch_id, stocktake_id, line_no, medicine_id, batch_id, is_found, batch_number, expiry_date, unit_cost, pack_size,
                    snapshot_on_hand, snapshot_sequence, snapshot_at, counted_quantity, counted_at, counted_by, round, edited_by)
                SELECT @line, @o, @b, @id, COALESCE(max(line_no), 0) + 1, @m, @batch, true, @number, @expiry, @cost, @packSize, @onHand, @sequence, @at, @quantity, @at, @u, @round, ARRAY[@u]
                FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id
                """, ("line", lineId), ("o", actor.OrganizationId), ("b", branchId), ("id", id), ("m", medicine.Id), ("batch", match?.BatchId), ("number", number), ("expiry", expiry), ("cost", input.UnitCost ?? medicine.LastPurchaseCost),
                ("packSize", medicine.PackSize), ("onHand", match?.OnHand ?? 0), ("sequence", match?.Sequence ?? 0L), ("at", now.UtcDateTime), ("quantity", input.CountedQuantity), ("u", actor.UserId), ("round", head!.Round));
            return Result<StocktakeLineView>.Success(await queries.LineAsync(s, actor, branchId, id, lineId));
        }, ct));
    }

    /// <summary>The cost of found stock is a decision of the approver, like in an adjustment (US-04-24-AC4). Possible until the approval.</summary>
    public async Task<Result<StocktakeLineView>> SetCostAsync(Actor actor, Guid branchId, Guid id, Guid lineId, UnitCostInput input, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.UnitCost("unitCost", input.UnitCost);
        if (errors.ToError() is { } invalid)
        {
            return Result<StocktakeLineView>.Failure(invalid);
        }

        return await db.TransactAsync(async s =>
        {
            var head = await StocktakeService.LockAsync(s, actor, branchId, id, exclusive: false);
            var line = head is null ? null : await LockLineAsync(s, actor, id, lineId);
            if ((line is null ? InventoryErrors.NotFound : head!.Status is not (StocktakeStatus.Counting or StocktakeStatus.PendingApproval) || line.BatchId is not null ? InventoryErrors.InvalidTransition(head.Status) : null) is { } refused)
            {
                return Result<StocktakeLineView>.Failure(refused);
            }

            await s.ExecuteAsync("UPDATE inventory.stocktake_lines SET unit_cost = @cost WHERE organization_id = @o AND id = @line", ("cost", input.UnitCost), ("o", actor.OrganizationId), ("line", lineId));
            await s.AuditAsync(actor, CountEvent, StocktakeService.DocumentType, id, new { line!.UnitCost }, new { lineId, input.UnitCost }, branchId);
            return Result<StocktakeLineView>.Success(await queries.LineAsync(s, actor, branchId, id, lineId));
        }, ct);
    }

    /// <summary>Ends the count. Every line is counted or excluded, and another person decides (US-04-24-AC5).</summary>
    public async Task<Result<StocktakeView>> SubmitAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var head = await StocktakeService.LockAsync(s, actor, branchId, id);
            if ((head is null ? InventoryErrors.NotFound : head.Check(ifMatch, StocktakeStatus.Counting)) is { } refused)
            {
                return Result<StocktakeView>.Failure(refused);
            }

            var stocktake = (await queries.ReadAsync(s, actor, branchId, id))!;
            if (stocktake.LineCount == 0)
            {
                return Result<StocktakeView>.Failure(Errors.Validation(("lines", "INVENTORY.DOCUMENT_LINES_INVALID")));
            }

            if (stocktake.OpenCount > 0)
            {
                var open = await s.QueryAsync($"SELECT t.id, t.medicine_id, t.number FROM ({StocktakeLines.Source}) t WHERE t.counted_quantity IS NULL AND t.exclude_reason IS NULL ORDER BY t.line_no LIMIT @max",
                    r => (object)new { lineId = r.GetGuid(0), medicineId = r.GetGuid(1), batchNumber = r.GetString(2) }, ("o", actor.OrganizationId), ("id", id), ("max", MaxNamed));
                return Result<StocktakeView>.Failure(InventoryErrors.StocktakeIncomplete(open, stocktake.OpenCount));
            }

            await s.ExecuteAsync("UPDATE inventory.stocktakes SET status = 'PendingApproval', submitted_at = @at, submitted_by = @u WHERE organization_id = @o AND id = @id",
                ("at", context.At.UtcDateTime), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, StocktakeService.StatusEvent, StocktakeService.DocumentType, id, new { status = StocktakeStatus.Counting },
                new { status = StocktakeStatus.PendingApproval, head!.Number, stocktake.LineCount, stocktake.ExcludedCount }, branchId);
            var counters = await s.QueryAsync("SELECT DISTINCT unnest(edited_by) FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id", r => r.GetGuid(0), ("o", actor.OrganizationId), ("id", id));
            await events.PublishAsync(PendingApproval.Notice(s, actor, branchId, StocktakeService.DocumentType, id, head.Number!, $"{id}:{head.Round}", "inventory.stocktakes.approve", [actor.UserId, .. counters]), s.Ct);
            return Result<StocktakeView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>
    /// A batch of the branch with this label that no open stocktake counts yet, one with stock if possible; null when the system
    /// does not know the label. A label can stand for several batches with other costs. An error when the date is another one, or
    /// when all of them are being counted.
    /// </summary>
    private static async Task<Result<Match?>> MatchAsync(DbSession s, Actor actor, Guid branchId, Guid id, Guid medicineId, string number, DateOnly expiry)
    {
        var known = await s.QueryAsync("""
            SELECT b.id, b.expiry_date, l.on_hand, l.last_movement_sequence, c.stocktake_id FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id
            LEFT JOIN inventory.stocktake_lines c ON c.batch_id = b.id AND c.in_progress
            WHERE b.organization_id = @o AND b.branch_id = @b AND b.medicine_id = @m AND b.batch_number = @number ORDER BY l.on_hand > 0 DESC, b.created_at DESC, b.id
            """, r => new Match(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetInt32(2), r.GetInt64(3), r.Get<Guid?>("stocktake_id")),
            ("o", actor.OrganizationId), ("b", branchId), ("m", medicineId), ("number", number));
        var same = known.Where(b => b.ExpiryDate == expiry).ToList();
        var free = same.Where(b => b.StocktakeId is null).ToList();
        return known.Count > 0 && same.Count == 0 ? Result<Match?>.Failure(InventoryErrors.ExpiryMismatch(medicineId, number, known[0].ExpiryDate))
            : free.Count > 0 || same.Count == 0 ? Result<Match?>.Success(free.FirstOrDefault())
            : same.Exists(b => b.StocktakeId == id) ? Result<Match?>.Failure(InventoryErrors.StocktakeLineExists)
            : Result<Match?>.Failure((await StocktakeService.OverlapAsync(s, actor.OrganizationId, [.. same.Select(b => b.BatchId)]))!);
    }

    private static Task<Line?> LockLineAsync(DbSession s, Actor actor, Guid id, Guid lineId)
        => s.FirstAsync("SELECT * FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id AND id = @line FOR UPDATE", r => new Line(
            r.Get<Guid>("medicine_id"), r.Get<Guid?>("batch_id"), r.Get<string>("batch_number"), r.Get<DateOnly?>("expiry_date"), r.Get<int>("round"), r.Get<DateTimeOffset>("snapshot_at"),
            r.Get<int?>("counted_quantity"), r.Get<DateTimeOffset?>("counted_at"), r.Get<Guid?>("counted_by"), r.Get<string>("exclude_reason"), r.Get<decimal?>("unit_cost")), ("o", actor.OrganizationId), ("id", id), ("line", lineId));

    /// <summary>Runs the work again when another stocktake took the batch at the same moment; then it is visible and gets a clear answer.</summary>
    private static async Task<Result<StocktakeLineView>> OpenBatchAsync(Func<Task<Result<StocktakeLineView>>> work)
    {
        try
        {
            return await work();
        }
        catch (PostgresException ex) when (ex.ConstraintName == StocktakeService.OpenBatchIndex)
        {
            return await work();
        }
    }
}
