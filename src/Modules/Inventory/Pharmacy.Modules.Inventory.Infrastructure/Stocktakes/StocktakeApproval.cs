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

public sealed record RecountInput(IReadOnlyList<Guid>? LineIds, string? Reason);

/// <summary>What the approver decides about a finished count (US-04-25).</summary>
public sealed class StocktakeApproval(Db db, StockContexts contexts, IMedicineLocks medicineLocks, StocktakeQueries queries)
{
    private const int MaxNamed = 50;

    private sealed record Line(Guid Id, Guid MedicineId, Guid? BatchId, string BatchNumber, DateOnly ExpiryDate, decimal? UnitCost, int PackSize, int? Counted);

    /// <summary>A line with its difference, read while its balance is locked.</summary>
    private sealed record Difference(Guid LineId, int Expected, int Variance);

    /// <summary>Sends lines back to the counters. Only these can be changed then, and their count starts empty.</summary>
    public async Task<Result<StocktakeView>> ReturnAsync(Actor actor, Guid branchId, Guid id, RecountInput input, string? ifMatch, CancellationToken ct)
    {
        var lineIds = (input.LineIds ?? []).Distinct().ToArray();
        var errors = new FieldErrors();
        errors.Reason("reason", input.Reason);
        errors.AddIf(lineIds.Length == 0, "lineIds", "COMMON.REQUIRED");
        if (errors.ToError() is { } invalid)
        {
            return Result<StocktakeView>.Failure(invalid);
        }

        return await db.TransactAsync(async s =>
        {
            var head = await StocktakeService.LockAsync(s, actor, branchId, id);
            if ((head is null ? InventoryErrors.NotFound : head.Check(ifMatch, StocktakeStatus.PendingApproval)) is { } refused)
            {
                return Result<StocktakeView>.Failure(refused);
            }

            var round = head!.Round + 1;
            (string, object?)[] parameters = [("o", actor.OrganizationId), ("id", id), ("ids", lineIds), ("round", round), ("reason", input.Reason.Clean())];
            var before = await s.QueryAsync("SELECT id, counted_quantity, exclude_reason FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id AND id = ANY(@ids)",
                r => new { LineId = r.GetGuid(0), CountedQuantity = r.Get<int?>("counted_quantity"), ExcludeReason = r.Get<string>("exclude_reason") }, parameters);
            if (before.Count < lineIds.Length)
            {
                return Result<StocktakeView>.Failure(Errors.Validation(("lineIds", "COMMON.NOT_FOUND")));
            }

            await s.ExecuteAsync("""
                UPDATE inventory.stocktake_lines SET counted_quantity = NULL, counted_at = NULL, counted_by = NULL, exclude_reason = NULL, exclude_note = NULL, round = @round WHERE organization_id = @o AND stocktake_id = @id AND id = ANY(@ids);
                UPDATE inventory.stocktakes SET status = 'Counting', round = @round, recount_reason = @reason, submitted_at = NULL, submitted_by = NULL WHERE organization_id = @o AND id = @id;
                """, parameters);
            await s.AuditAsync(actor, StocktakeService.StatusEvent, StocktakeService.DocumentType, id, new { status = head.Status, head.SubmittedBy, lines = before }, new { status = StocktakeStatus.Counting, head.Number, reason = input.Reason.Clean() }, branchId);
            return Result<StocktakeView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>
    /// Writes the differences to the stock of this moment, in one transaction or not at all. Sales since the count stay as they
    /// are, because the difference is added and the counted number is not. Lock order: idempotency record, stocktake, medicines, and
    /// then all balances in one step.
    /// </summary>
    /// <param name="ifMatch">Optional: refuses the approval when the stocktake was counted again after the user saw it.</param>
    public async Task<Result<StocktakeView>> ApproveAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, IdempotentRequest request, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var head = await StocktakeService.LockAsync(s, actor, branchId, id);
            var counted = head is not null && await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id AND @u = ANY(edited_by))",
                ("o", actor.OrganizationId), ("id", id), ("u", actor.UserId));
            var refused = head is null ? InventoryErrors.NotFound
                : head.Status != StocktakeStatus.PendingApproval ? InventoryErrors.InvalidTransition(head.Status)
                : head.SubmittedBy == actor.UserId || counted ? InventoryErrors.SelfApprovalNotAllowed
                : ifMatch is not null && ifMatch != head.Etag ? Errors.Concurrency : null;
            var posted = refused is null ? await PostAsync(s, context, id) : Result<StocktakeTotals>.Failure(refused);
            if (!posted.IsSuccess)
            {
                return Result<StocktakeView>.Failure(posted.Error!);
            }

            await s.ExecuteAsync("UPDATE inventory.stocktakes SET status = 'Posted', approved_at = @at, approved_by = @u WHERE organization_id = @o AND id = @id",
                ("at", context.At.UtcDateTime), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "INVENTORY.STOCKTAKE_APPROVED", StocktakeService.DocumentType, id, new { status = head!.Status, head.SubmittedBy },
                new { status = StocktakeStatus.Posted, head.Number, varianceLines = posted.Value!.Lines, surplus = posted.Value.Surplus, shortage = posted.Value.Shortage }, branchId);
            return Result<StocktakeView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    private async Task<Result<StocktakeTotals>> PostAsync(DbSession s, StockContext context, Guid id)
    {
        (string, object?)[] parameters = [("o", context.OrganizationId), ("id", id)];
        var lines = await s.QueryAsync($"SELECT * FROM ({StocktakeLines.Source}) t ORDER BY t.line_no", r => new Line(r.Get<Guid>("id"), r.Get<Guid>("medicine_id"), r.Get<Guid?>("batch_id"), r.Get<string>("number")!,
            r.Get<DateOnly>("expiry"), r.Get<decimal?>("cost"), r.Get<int>("pack_size"), r.Get<int?>("counted_quantity")), parameters);

        // Before the balances, because any line may turn out to add stock.
        var medicines = await medicineLocks.LockAsync(s.Transaction!, context.OrganizationId, [.. lines.Where(l => l.Counted is not null).Select(l => l.MedicineId)], s.Ct);
        var created = await CreateFoundAsync(s, context, [.. lines.Where(l => l.BatchId is null && l.Counted > 0)], medicines);
        if (!created.IsSuccess)
        {
            return Result<StocktakeTotals>.Failure(created.Error!);
        }

        var stock = await StockLedger.LockAsync(s, context, [.. lines.Select(l => l.BatchId).OfType<Guid>(), .. created.Value!.Values]);
        // Read after the locks: from here on no movement is added to these batches.
        var differences = (await s.QueryAsync($"SELECT t.id, t.due, t.difference FROM ({StocktakeLines.Source}) t WHERE t.counted_quantity IS NOT NULL AND t.batch_id IS NOT NULL",
            r => new Difference(r.GetGuid(0), r.GetInt32(1), r.GetInt32(2)), parameters)).ToDictionary(d => d.LineId);
        var changes = lines.Where(l => l.Counted is not null).Select(l => (Line: l, BatchId: l.BatchId ?? created.Value.GetValueOrDefault(l.Id), Difference: differences.GetValueOrDefault(l.Id) ?? new Difference(l.Id, 0, l.Counted!.Value))).ToList();

        var impossible = changes.Where(c => c.Difference.Variance < 0 && -c.Difference.Variance > stock.Get(c.BatchId).Available).Select(c => c.Line).ToList();
        if (impossible.Count > 0)
        {
            return Result<StocktakeTotals>.Failure(Conflict(impossible));
        }

        if (changes.Find(c => c.Difference.Variance > 0 && medicines[c.Line.MedicineId].PackSize != c.Line.PackSize) is { Line: { } repacked })
        {
            return Result<StocktakeTotals>.Failure(InventoryErrors.PackSizeChanged(repacked.MedicineId));
        }

        var postings = changes.Where(c => c.Difference.Variance != 0)
            .Select(c => new Posting(c.BatchId, c.Difference.Variance > 0 ? MovementType.StocktakeSurplus : MovementType.StocktakeShortage, Math.Abs(c.Difference.Variance), c.Line.Id)).ToList();
        if (postings.Count > 0 && await StockLedger.PostAsync(s, context, stock, id, postings) is { } error)
        {
            return Result<StocktakeTotals>.Failure(error);
        }

        await s.ExecuteAsync("""
            UPDATE inventory.stocktake_lines l SET batch_id = COALESCE(n.batch, l.batch_id), expected = n.expected, variance = n.variance, variance_value = round(n.variance * COALESCE(b.unit_cost, l.unit_cost, 0), 2)
            FROM unnest(@ids, @batches, @expected, @variances) AS n (id, batch, expected, variance) LEFT JOIN inventory.batches b ON b.id = n.batch WHERE l.organization_id = @o AND l.id = n.id
            """, [.. parameters, ("ids", changes.Select(c => c.Line.Id).ToArray()), ("batches", changes.Select(c => c.BatchId == Guid.Empty ? (Guid?)null : c.BatchId).ToArray()),
            ("expected", changes.Select(c => c.Difference.Expected).ToArray()), ("variances", changes.Select(c => c.Difference.Variance).ToArray())]);
        await s.ExecuteAsync("UPDATE inventory.stocktake_lines SET in_progress = false WHERE organization_id = @o AND stocktake_id = @id", parameters);
        return Result<StocktakeTotals>.Success((await s.FirstAsync("""
            SELECT (count(*) FILTER (WHERE variance <> 0))::integer, COALESCE(sum(variance_value) FILTER (WHERE variance_value > 0), 0), COALESCE(sum(variance_value) FILTER (WHERE variance_value < 0), 0)
            FROM inventory.stocktake_lines WHERE organization_id = @o AND stocktake_id = @id
            """, r => new StocktakeTotals(r.GetInt32(0), r.GetDecimal(1), r.GetDecimal(2), 0), parameters))!);
    }

    /// <summary>The batches that the system did not know, with their line. When one is known by now, a delivery may hold the same packs: they are counted again.</summary>
    private static async Task<Result<Dictionary<Guid, Guid>>> CreateFoundAsync(DbSession s, StockContext context, List<Line> found, IReadOnlyDictionary<Guid, LockedMedicine> medicines)
    {
        if (found.Count == 0)
        {
            return Result<Dictionary<Guid, Guid>>.Success([]);
        }

        if (found.Find(l => !medicines[l.MedicineId].IsActive) is { } inactive)
        {
            return Result<Dictionary<Guid, Guid>>.Failure(InventoryErrors.MedicineInactive(inactive.MedicineId));
        }

        if (found.Where(l => l.UnitCost is null).ToList() is { Count: > 0 } withoutCost)
        {
            return Result<Dictionary<Guid, Guid>>.Failure(InventoryErrors.StocktakeCostMissing([.. withoutCost.Take(MaxNamed).Select(Name)]));
        }

        var known = (await s.QueryAsync("""
            SELECT DISTINCT b.medicine_id, b.batch_number FROM inventory.batches b JOIN unnest(@medicines, @numbers) AS n (medicine, number) ON b.medicine_id = n.medicine AND b.batch_number = n.number
            WHERE b.organization_id = @o AND b.branch_id = @b
            """, r => (r.GetGuid(0), r.GetString(1)), ("o", context.OrganizationId), ("b", context.BranchId),
            ("medicines", found.Select(l => l.MedicineId).ToArray()), ("numbers", found.Select(l => l.BatchNumber).ToArray()))).ToHashSet();
        if (found.Where(l => known.Contains((l.MedicineId, l.BatchNumber))).ToList() is { Count: > 0 } arrived)
        {
            return Result<Dictionary<Guid, Guid>>.Failure(Conflict(arrived));
        }

        static BatchKey KeyOf(Line l) => new(l.MedicineId, l.BatchNumber, l.ExpiryDate, l.UnitCost!.Value, null);
        var batches = await InboundBatches.FindOrCreateAsync(s, context, [.. found.Select(KeyOf)]);
        return batches.IsSuccess
            ? Result<Dictionary<Guid, Guid>>.Success(found.ToDictionary(l => l.Id, l => batches.Value![KeyOf(l)]))
            : Result<Dictionary<Guid, Guid>>.Failure(batches.Error!);
    }

    private static Error Conflict(List<Line> lines) => InventoryErrors.StocktakeVarianceConflict([.. lines.Take(MaxNamed).Select(Name)]);

    private static object Name(Line line) => new { lineId = line.Id, medicineId = line.MedicineId, batchNumber = line.BatchNumber };
}
