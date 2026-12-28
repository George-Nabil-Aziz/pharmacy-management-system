using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stocktakes;

/// <param name="Type"><c>Full</c>, or <c>Cycle</c> with medicines, categories or both.</param>
public sealed record StocktakeInput(string? Type, string? Note, IReadOnlyList<Guid>? MedicineIds, IReadOnlyList<Guid>? CategoryIds);

/// <summary>Creates, starts and cancels stocktakes (US-04-23).</summary>
public sealed class StocktakeService(Db db, StockContexts contexts, ICatalogQueries catalog, IDocumentNumbers numbers, StocktakeQueries queries)
{
    internal const string DocumentType = "Stocktake";
    internal const string StatusEvent = "INVENTORY.STOCKTAKE_STATUS_CHANGED";
    internal const string OpenBatchIndex = "ux_stocktake_lines_open_batch";
    private const int MaxScope = 500;
    private const int MaxOverlaps = 50;

    /// <param name="Etag">Version of the row, for <c>If-Match</c>.</param>
    internal sealed record Head(string Status, int Round, string? Number, Guid? SubmittedBy, string Etag)
    {
        /// <summary>Null when the stocktake is in one of these states and the user saw its present version.</summary>
        public Error? Check(string? ifMatch, params string[] allowed)
            => !allowed.Contains(Status) ? InventoryErrors.InvalidTransition(Status) : ifMatch is null ? Errors.PreconditionRequired : ifMatch != Etag ? Errors.Concurrency : null;
    }

    public async Task<Result<StocktakeView>> CreateAsync(Actor actor, Guid branchId, StocktakeInput input, CancellationToken ct)
    {
        var (medicineIds, categoryIds) = ((input.MedicineIds ?? []).Distinct().ToArray(), (input.CategoryIds ?? []).Distinct().ToArray());
        var errors = new FieldErrors();
        errors.AddIf(input.Type is null || !StocktakeType.All.Contains(input.Type), "type", "COMMON.INVALID_ENUM");
        errors.AddIf(input.Note.Clean()?.Length > 1000, "note", "COMMON.MAX_LENGTH");
        errors.AddIf(medicineIds.Length > MaxScope, "medicineIds", "COMMON.OUT_OF_RANGE");
        errors.AddIf(categoryIds.Length > MaxScope, "categoryIds", "COMMON.OUT_OF_RANGE");
        errors.AddIf((await catalog.GetMedicinesAsync(actor.OrganizationId, null, medicineIds, null, ct)).Count < medicineIds.Length, "medicineIds", "COMMON.NOT_FOUND");
        if (errors.ToError() is { } invalid)
        {
            return Result<StocktakeView>.Failure(invalid);
        }

        if ((input.Type == StocktakeType.Cycle) != (medicineIds.Length + categoryIds.Length > 0))
        {
            return Result<StocktakeView>.Failure(InventoryErrors.StocktakeScopeInvalid);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        var id = Guid.CreateVersion7();
        try
        {
            return await db.TransactAsync(async s =>
            {
                await s.ExecuteAsync("""
                    INSERT INTO inventory.stocktakes (id, organization_id, branch_id, type, note, created_at, created_by) VALUES (@id, @o, @b, @type, @note, @at, @u);
                    INSERT INTO inventory.stocktake_scopes (organization_id, stocktake_id, medicine_id, category_id)
                    SELECT @o, @id, m, NULL FROM unnest(@medicines) AS m UNION ALL SELECT @o, @id, NULL, c FROM unnest(@categories) AS c;
                    """, ("id", id), ("o", actor.OrganizationId), ("b", branchId), ("type", input.Type), ("note", input.Note.Clean()), ("at", context.At.UtcDateTime), ("u", actor.UserId),
                    ("medicines", medicineIds), ("categories", categoryIds));
                return Result<StocktakeView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
            }, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return Result<StocktakeView>.Failure(Errors.Validation(("categoryIds", "COMMON.NOT_FOUND")));
        }
    }

    /// <summary>
    /// Takes the snapshot: one line for each batch with stock, whatever its state, with its quantity and the number of its last
    /// movement. Nothing stays locked afterwards, so the pharmacy sells while people count.
    /// </summary>
    public async Task<Result<StocktakeView>> StartAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, CancellationToken ct)
    {
        var scope = await ScopeAsync(actor, id, ct);
        try
        {
            return await StartAsync(actor, branchId, id, ifMatch, scope, ct);
        }
        catch (PostgresException ex) when (ex.ConstraintName == OpenBatchIndex)
        {
            // Another stocktake with the same batch started at the same moment. Now it is there, and this names its batches.
            return await StartAsync(actor, branchId, id, ifMatch, scope, ct);
        }
    }

    private async Task<Result<StocktakeView>> StartAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, Guid[] medicineIds, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var head = await LockAsync(s, actor, branchId, id);
            if ((head is null ? InventoryErrors.NotFound : head.Check(ifMatch, StocktakeStatus.Draft)) is { } refused)
            {
                return Result<StocktakeView>.Failure(refused);
            }

            // Only batches that hold stock at this moment. In the order of the ids, as every posting locks them.
            var stock = await s.QueryAsync("""
                SELECT batch_id, medicine_id FROM inventory.batch_balances WHERE organization_id = @o AND branch_id = @b AND medicine_id = ANY(@medicines) AND on_hand > 0 ORDER BY batch_id FOR SHARE
                """, r => (Batch: r.GetGuid(0), Medicine: r.GetGuid(1)), ("o", actor.OrganizationId), ("b", branchId), ("medicines", medicineIds));
            var batches = stock.Select(b => b.Batch).ToArray();
            if (await OverlapAsync(s, actor.OrganizationId, batches) is { } overlap)
            {
                return Result<StocktakeView>.Failure(overlap);
            }

            var inStock = stock.Select(b => b.Medicine).ToHashSet();
            var counted = medicineIds.Where(inStock.Contains).ToArray();
            var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, counted, s.Transaction, s.Ct);
            await s.ExecuteAsync("""
                INSERT INTO inventory.stocktake_lines (id, organization_id, branch_id, stocktake_id, line_no, medicine_id, batch_id, pack_size, snapshot_on_hand, snapshot_sequence, snapshot_at)
                SELECT gen_random_uuid(), @o, @b, @id, row_number() OVER (ORDER BY m.position, b.expiry_date, b.batch_number, b.id), b.medicine_id, b.id, m.pack_size, l.on_hand, l.last_movement_sequence, @at
                FROM unnest(@medicines, @packSizes) WITH ORDINALITY AS m (id, pack_size, position)
                JOIN inventory.batches b ON b.organization_id = @o AND b.branch_id = @b AND b.medicine_id = m.id JOIN inventory.batch_balances l ON l.batch_id = b.id
                WHERE b.id = ANY(@batches)
                """, ("o", actor.OrganizationId), ("b", branchId), ("id", id), ("at", context.At.UtcDateTime), ("medicines", counted), ("packSizes", counted.Select(m => medicines[m].PackSize).ToArray()), ("batches", batches));
            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, context.BranchCode, "STK", context.BusinessDate.Year, s.Ct);
            await s.ExecuteAsync("UPDATE inventory.stocktakes SET status = 'Counting', number = @number, started_at = @at, started_by = @u WHERE organization_id = @o AND id = @id",
                ("number", number), ("at", context.At.UtcDateTime), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, StatusEvent, DocumentType, id, new { status = StocktakeStatus.Draft }, new { status = StocktakeStatus.Counting, number, lineCount = batches.Length }, branchId);
            return Result<StocktakeView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>Ends a stocktake that is not posted; no stock changes and its batches can be counted elsewhere (BR-04-033).</summary>
    public async Task<Result<StocktakeView>> CancelAsync(Actor actor, Guid branchId, Guid id, string? reason, string? ifMatch, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Reason("reason", reason);
        if (errors.ToError() is { } invalid)
        {
            return Result<StocktakeView>.Failure(invalid);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var head = await LockAsync(s, actor, branchId, id);
            if ((head is null ? InventoryErrors.NotFound : head.Check(ifMatch, StocktakeStatus.Draft, StocktakeStatus.Counting, StocktakeStatus.PendingApproval)) is { } refused)
            {
                return Result<StocktakeView>.Failure(refused);
            }

            await s.ExecuteAsync("""
                UPDATE inventory.stocktakes SET status = 'Cancelled', cancelled_at = @at, cancelled_by = @u, cancel_reason = @reason WHERE organization_id = @o AND id = @id;
                UPDATE inventory.stocktake_lines SET in_progress = false WHERE organization_id = @o AND stocktake_id = @id;
                """, ("at", context.At.UtcDateTime), ("u", actor.UserId), ("reason", reason.Clean()), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, StatusEvent, DocumentType, id, new { status = head!.Status }, new { status = StocktakeStatus.Cancelled, head.Number, reason = reason.Clean() }, branchId);
            return Result<StocktakeView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>The medicines to count, in the order of their names. The scope of a draft never changes, so it is read before the transaction.</summary>
    private async Task<Guid[]> ScopeAsync(Actor actor, Guid id, CancellationToken ct)
    {
        List<(Guid? Medicine, Guid? Category)> scope;
        await using (var s = await db.OpenAsync(ct))
        {
            scope = await s.QueryAsync("SELECT medicine_id, category_id FROM inventory.stocktake_scopes WHERE organization_id = @o AND stocktake_id = @id",
                r => (r.Get<Guid?>("medicine_id"), r.Get<Guid?>("category_id")), ("o", actor.OrganizationId), ("id", id));
        }

        var all = await catalog.FindIdsAsync(actor.OrganizationId, null, null, ct);
        if (scope.Count == 0)
        {
            return [.. all];
        }

        var chosen = scope.Select(l => l.Medicine).OfType<Guid>().ToHashSet();
        foreach (var category in scope.Select(l => l.Category).OfType<Guid>())
        {
            chosen.UnionWith(await catalog.FindIdsAsync(actor.OrganizationId, null, category, ct));
        }

        return [.. all.Where(chosen.Contains)];
    }

    /// <summary>The state of a stocktake, locked until the transaction ends; null when it is not one of this branch.</summary>
    /// <param name="exclusive">False for work on single lines: several people count at once, but not while the status changes.</param>
    internal static async Task<Head?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id, bool exclusive = true)
        => await s.FirstAsync($"SELECT status, round, number, submitted_by, xmin::text AS etag FROM inventory.stocktakes WHERE organization_id = @o AND branch_id = @b AND id = @id FOR {(exclusive ? "UPDATE" : "SHARE")}",
            r => new Head(r.GetString(0), r.GetInt32(1), r.Get<string>("number"), r.Get<Guid?>("submitted_by"), r.ETag()), ("o", actor.OrganizationId), ("b", branchId), ("id", id));

    /// <summary>BR-04-022: names up to 50 of these batches that another open stocktake counts; null when there is none.</summary>
    internal static async Task<Error?> OverlapAsync(DbSession s, Guid organizationId, Guid[] batchIds)
    {
        var overlaps = await s.QueryAsync("""
            SELECT b.id, b.medicine_id, b.batch_number, t.number FROM inventory.stocktake_lines l JOIN inventory.batches b ON b.id = l.batch_id JOIN inventory.stocktakes t ON t.id = l.stocktake_id
            WHERE l.organization_id = @o AND l.in_progress AND l.batch_id = ANY(@ids) ORDER BY t.number, l.line_no LIMIT @max
            """, r => (object)new { batchId = r.GetGuid(0), medicineId = r.GetGuid(1), batchNumber = r.GetString(2), stocktakeNumber = r.GetString(3) }, ("o", organizationId), ("ids", batchIds), ("max", MaxOverlaps));
        return overlaps.Count == 0 ? null : InventoryErrors.StocktakeScopeOverlap(overlaps);
    }
}
