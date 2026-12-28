using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

/// <param name="Expiry">A date or a month such as <c>03/2027</c>.</param>
/// <param name="UnitCost">Cost of one base unit.</param>
/// <param name="Packs">Whole packs; added to <paramref name="Units"/>.</param>
/// <param name="Units">Base units.</param>
public sealed record OpeningBalanceLineInput(Guid MedicineId, string? BatchNumber, string? Expiry, decimal? UnitCost, int? Packs, int? Units, decimal? SellingPriceOverride);

public sealed record OpeningBalanceInput(string? Note, IReadOnlyList<OpeningBalanceLineInput?>? Lines);

public sealed record OpeningBalanceLock(bool Locked, DateTimeOffset? LockedAt, Guid? LockedBy);

/// <summary>The stock a branch already has when it starts to use the system (US-04-09).</summary>
public sealed class OpeningBalanceService(Db db, StockDocuments documents, StockContexts contexts, ICatalogQueries catalog, IMedicineLocks medicineLocks, IDocumentNumbers numbers)
{
    public const int MaxLines = 5000;

    public async Task<Result<StockDocumentView>> SaveAsync(Actor actor, Guid branchId, Guid? id, OpeningBalanceInput input, string? ifMatch, CancellationToken ct)
    {
        var inputs = (input.Lines ?? []).OfType<OpeningBalanceLineInput>().ToList(); // drops JSON nulls
        if (inputs.Count is < 1 or > MaxLines)
        {
            return Result<StockDocumentView>.Failure(BuildingBlocks.Web.Errors.Validation(("lines", "INVENTORY.DOCUMENT_LINES_INVALID")));
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. inputs.Select(l => l.MedicineId).Distinct()], null, ct);
        var errors = new FieldErrors();
        errors.AddIf(input.Note?.Trim().Length > 1000, "note", "COMMON.MAX_LENGTH");
        var lines = new List<DocumentLine>(inputs.Count);
        for (var i = 0; i < inputs.Count; i++)
        {
            var (line, prefix) = (inputs[i], $"lines[{i}].");
            var medicine = medicines.GetValueOrDefault(line.MedicineId);
            var quantity = PackQuantity.ToBaseUnits(line.Packs, line.Units, medicine?.PackSize ?? 1);
            errors.AddIf(quantity is null, prefix + "quantity", "INVENTORY.INVALID_QUANTITY");
            lines.Add(Line(errors, prefix, context, line.MedicineId, medicine, line.BatchNumber, BatchFormat.ParseExpiry(line.Expiry), line.UnitCost, quantity ?? 1, line.SellingPriceOverride));
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<StockDocumentView>.Failure(invalid);
        }

        await using (var s = await db.OpenAsync(ct))
        {
            if (await IsLockedAsync(s, actor.OrganizationId, branchId))
            {
                return Result<StockDocumentView>.Failure(InventoryErrors.OpeningBalanceLocked);
            }

            foreach (var (line, field, code) in await FindConflictsAsync(s, context, lines))
            {
                errors.AddIf(true, $"lines[{line}].{field}", code);
            }
        }

        if (errors.ToError() is { } conflict)
        {
            return Result<StockDocumentView>.Failure(conflict);
        }

        return await documents.SaveDraftAsync(actor, branchId, DocumentType.OpeningBalance, id, ifMatch, input.Note.Clean(), null, Merge(lines), context, ct,
            actor.Can(BatchCorrection.PricePermission) ? null : s => CorrectionDrafts.CheckPricesAsync(s, actor, id, lines, "sellingPriceOverride"));
    }

    /// <summary>Checks one line of new stock and builds it. Expired stock is accepted: it has to be written off (E-16).</summary>
    internal static DocumentLine Line(FieldErrors errors, string prefix, StockContext context, Guid medicineId, CatalogMedicine? medicine, string? batchNumber, DateOnly? expiry, decimal? unitCost, int quantity, decimal? price)
    {
        var number = BatchFormat.NormalizeNumber(batchNumber);
        errors.AddIf(medicine is null, prefix + "medicineId", "COMMON.NOT_FOUND");
        errors.AddIf(medicine?.IsActive == false, prefix + "medicineId", "INVENTORY.MEDICINE_INACTIVE");
        errors.Batch(prefix, number, expiry, unitCost, context, allowExpired: true);
        errors.SellingPrice(prefix + "sellingPriceOverride", price);
        return new DocumentLine
        {
            MedicineId = medicineId,
            Direction = Direction.Increase,
            BatchNumber = number,
            ExpiryDate = expiry ?? default(DateOnly),
            UnitCost = unitCost ?? 0,
            SellingPriceOverride = price,
            PackSize = medicine?.PackSize ?? 1,
            Quantity = quantity,
        };
    }

    /// <summary>
    /// Valid lines that contradict each other or the batches in stock: another expiry date for a known number, or another price for
    /// one batch. Checked early so that the user sees all of them; the posting checks the expiry dates again under its locks.
    /// </summary>
    internal static async Task<List<(int Line, string Field, string Code)>> FindConflictsAsync(DbSession s, StockContext context, IReadOnlyList<DocumentLine> lines)
    {
        var mismatched = (await InboundBatches.FindExpiryMismatchesAsync(s, context, [.. lines.Select(KeyOf)])).ToHashSet();
        var prices = lines.ToLookup(KeyOf, l => l.SellingPriceOverride);
        var repriced = (await InboundBatches.FindPriceConflictsAsync(s, context, PricesOf(lines))).ToHashSet();
        var conflicts = new List<(int, string, string)>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (mismatched.Contains(KeyOf(lines[i])))
            {
                conflicts.Add((i, "expiryDate", "INVENTORY.BATCH_EXPIRY_MISMATCH"));
            }

            if (prices[KeyOf(lines[i])].First() != lines[i].SellingPriceOverride || (lines[i].SellingPriceOverride is not null && repriced.Contains(KeyOf(lines[i]))))
            {
                conflicts.Add((i, "sellingPriceOverride", "INVENTORY.SELLING_PRICE_INVALID"));
            }
        }

        return conflicts;
    }

    /// <summary>Lines of the same batch become one line (E-15).</summary>
    internal static List<DocumentLine> Merge(IEnumerable<DocumentLine> lines)
        => [.. lines.GroupBy(l => (KeyOf(l), l.SellingPriceOverride)).SelectMany(Merged)];

    private static IEnumerable<DocumentLine> Merged(IGrouping<(BatchKey, decimal?), DocumentLine> group)
    {
        var total = group.Sum(l => (long)l.Quantity);
        return total <= BatchStock.MaxQuantity ? [group.First() with { Quantity = (int)total }] : group; // two lines when one cannot hold the quantity
    }

    internal static Dictionary<BatchKey, decimal> PricesOf(IEnumerable<DocumentLine> lines)
        => lines.Where(l => l.SellingPriceOverride is not null).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First().SellingPriceOverride!.Value);

    /// <summary>
    /// The prices of lines that describe a batch, for a posting that has the locks: the batch may have arrived since the draft was
    /// saved. The errors name the lines by their place in <paramref name="lines"/>, which has to be the whole document.
    /// </summary>
    internal static async Task<Error?> CheckPricesAsync(DbSession s, StockContext context, IReadOnlyList<DocumentLine> lines, string field)
    {
        var priced = lines.Index().Where(l => l.Item.BatchId is null && l.Item.SellingPriceOverride is not null).ToList();
        var prices = PricesOf(priced.Select(l => l.Item));
        var repriced = (await InboundBatches.FindPriceConflictsAsync(s, context, prices)).ToHashSet();
        var wrong = priced.Where(l => repriced.Contains(KeyOf(l.Item)) || prices[KeyOf(l.Item)] != l.Item.SellingPriceOverride).ToList();
        return wrong.Count == 0 ? null : Errors.Validation([.. wrong.Select(l => ($"lines[{l.Index}].{field}", "INVENTORY.SELLING_PRICE_INVALID"))]);
    }

    internal static BatchKey KeyOf(DocumentLine line) => new(line.MedicineId, line.BatchNumber!, line.ExpiryDate!.Value, line.UnitCost!.Value, null);

    /// <summary>Creates the batches and their first movements. No approval is needed (BR-04-016).</summary>
    /// <param name="ifMatch">Optional: refuses the posting when the draft was edited after the user saw it.</param>
    public async Task<Result<StockDocumentView>> PostAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, IdempotentRequest request, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var document = await StockDocuments.FindAsync(s, actor, branchId, DocumentType.OpeningBalance, id, forUpdate: true);
            await s.ExecuteAsync("SELECT pg_advisory_xact_lock_shared(@key)", ("key", LockKey(branchId)));
            var refused = document is null ? InventoryErrors.NotFound
                : document.Status != DocumentStatus.Draft ? InventoryErrors.InvalidTransition(document.Status)
                : ifMatch is not null && ifMatch != document.Etag ? Errors.Concurrency
                : await IsLockedAsync(s, actor.OrganizationId, branchId) ? InventoryErrors.OpeningBalanceLocked : null;
            if (refused is not null)
            {
                return Result<StockDocumentView>.Failure(refused);
            }

            var lines = await StockDocuments.LinesAsync(s, actor.OrganizationId, id);
            var locked = await medicineLocks.LockAsync(s.Transaction!, actor.OrganizationId, [.. lines.Select(l => l.MedicineId)], s.Ct);
            if (InventoryLedger.CheckMedicines(locked, lines.Select(l => (l.MedicineId, l.PackSize))) is { } medicineRefused)
            {
                return Result<StockDocumentView>.Failure(medicineRefused);
            }

            if (await CheckPricesAsync(s, context, lines, "sellingPriceOverride") is { } repriced)
            {
                return Result<StockDocumentView>.Failure(repriced);
            }

            var batches = await InboundBatches.FindOrCreateAsync(s, context, [.. lines.Select(KeyOf)], PricesOf(lines));
            if (!batches.IsSuccess)
            {
                return Result<StockDocumentView>.Failure(batches.Error!);
            }

            // The tables are empty when a pharmacy starts. Without statistics PostgreSQL reads all new batches again for the foreign
            // key check of every balance and movement, which takes half a minute for 5,000 lines instead of a second.
            await s.ExecuteAsync("ANALYZE inventory.batches, inventory.batch_balances");
            var stock = await StockLedger.LockAsync(s, context, [.. lines.Select(l => batches.Value![KeyOf(l)])]);
            if (await StockLedger.PostAsync(s, context, stock, id, [.. lines.Select(l => new Posting(batches.Value![KeyOf(l)], MovementType.OpeningBalance, l.Quantity, l.Id))]) is { } error)
            {
                return Result<StockDocumentView>.Failure(error);
            }

            var value = Money.Of(lines.Sum(l => l.Quantity * l.UnitCost!.Value)).RoundToDocument().Amount;
            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, context.BranchCode, "OPB", context.BusinessDate.Year, s.Ct);
            await s.ExecuteAsync("UPDATE inventory.stock_documents SET status = 'Posted', number = @number, value_amount = @value, submitted_at = @at, submitted_by = @u WHERE organization_id = @o AND id = @id",
                ("number", number), ("value", value), ("at", context.At.UtcDateTime), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "INVENTORY.OPENING_BALANCE_POSTED", DocumentType.OpeningBalance, id, after: new { number, lines = lines.Count, value }, branchId: branchId);
            return Result<StockDocumentView>.Success((await StockDocuments.FindAsync(s, actor, branchId, DocumentType.OpeningBalance, id))!);
        }, ct);
    }

    public async Task<OpeningBalanceLock> GetLockAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await FindLockAsync(s, actor.OrganizationId, branchId);
    }

    /// <summary>Ends the opening balances of the branch for good. Waits for a running posting; repeating it changes nothing.</summary>
    public async Task<Result<OpeningBalanceLock>> LockAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT pg_advisory_xact_lock(@key)", ("key", LockKey(branchId)));
            if (await s.ExecuteAsync("INSERT INTO inventory.opening_balance_locks (organization_id, branch_id, locked_at, locked_by) VALUES (@o, @b, @at, @u) ON CONFLICT DO NOTHING",
                ("o", actor.OrganizationId), ("b", branchId), ("at", context.At.UtcDateTime), ("u", actor.UserId)) == 1)
            {
                await s.AuditAsync(actor, "INVENTORY.OPENING_BALANCE_LOCKED", "Branch", branchId, after: new { locked = true }, branchId: branchId);
            }

            return Result<OpeningBalanceLock>.Success(await FindLockAsync(s, actor.OrganizationId, branchId));
        }, ct);
    }

    internal static async Task<bool> IsLockedAsync(DbSession s, Guid organizationId, Guid branchId) => (await FindLockAsync(s, organizationId, branchId)).Locked;

    private static async Task<OpeningBalanceLock> FindLockAsync(DbSession s, Guid organizationId, Guid branchId)
        => await s.FirstAsync("SELECT locked_at, locked_by FROM inventory.opening_balance_locks WHERE organization_id = @o AND branch_id = @b",
            r => new OpeningBalanceLock(true, r.GetFieldValue<DateTimeOffset>(0), r.GetGuid(1)), ("o", organizationId), ("b", branchId)) ?? new OpeningBalanceLock(false, null, null);

    /// <summary>Postings share this lock and locking takes it alone, so no posting ends after the opening balances are locked.</summary>
    private static long LockKey(Guid branchId) => BitConverter.ToInt64(branchId.ToByteArray(), 8);
}
