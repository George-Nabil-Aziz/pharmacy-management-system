using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

/// <summary>
/// A batch that is not in the system (found stock), or the right label for a batch in a reclassification, where only the
/// number and expiry date count and a missing one stays as it is.
/// </summary>
/// <param name="UnitCost">Cost of one base unit; without it the last purchase cost of the medicine is used, or 0 when that is not known (BR-04-031).</param>
public sealed record NewBatchInput(Guid? MedicineId, string? BatchNumber, string? Expiry, decimal? UnitCost, decimal? SellingPriceOverride);

/// <param name="BatchId">The batch to correct. Leave it out for found stock.</param>
/// <param name="Direction"><c>Increase</c> or <c>Decrease</c>; not used for found stock and reclassifications.</param>
/// <param name="Quantity">Base units.</param>
public sealed record AdjustmentLineInput(Guid? BatchId, NewBatchInput? NewBatch, string? Direction, int? Quantity, string? ReasonCode, string? Note);

public sealed record AdjustmentInput(string? Note, IReadOnlyList<AdjustmentLineInput?>? Lines);

public sealed record WriteOffLineInput(Guid? BatchId, int? Quantity, string? Note);

/// <param name="Type"><c>Damaged</c> or <c>Expired</c>.</param>
public sealed record WriteOffInput(string? Type, string? Note, IReadOnlyList<WriteOffLineInput?>? Lines);

/// <summary>Drafts of adjustments (US-04-11) and write-offs (US-04-13).</summary>
public sealed class CorrectionDrafts(Db db, StockDocuments documents, StockContexts contexts, ICatalogQueries catalog)
{
    private const int MaxLines = 500;

    public async Task<Result<StockDocumentView>> SaveAdjustmentAsync(Actor actor, Guid branchId, Guid? id, AdjustmentInput input, string? ifMatch, CancellationToken ct)
    {
        var inputs = (input.Lines ?? []).OfType<AdjustmentLineInput>().ToList(); // drops JSON nulls
        var errors = StartCheck(input.Note, inputs.Select(l => l.BatchId).ToList());
        if (errors.ToError() is { } unusable)
        {
            return Result<StockDocumentView>.Failure(unusable);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        var batches = await ReadBatchesAsync(context, inputs.Select(l => l.BatchId), ct);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null,
            [.. inputs.Select(l => l.NewBatch?.MedicineId).OfType<Guid>().Concat(batches.Values.Select(b => b.MedicineId)).Distinct()], null, ct);
        var lines = new List<DocumentLine>();
        for (var i = 0; i < inputs.Count; i++)
        {
            var (line, prefix) = (inputs[i], $"lines[{i}].");
            errors.AddIf(!AdjustmentReason.All.Contains(line.ReasonCode), prefix + "reasonCode", "COMMON.INVALID_ENUM");
            errors.Quantity(prefix + "quantity", line.Quantity);
            errors.AddIf(line.Note?.Trim().Length > 500, prefix + "note", "COMMON.MAX_LENGTH");
            errors.AddIf(line.ReasonCode == AdjustmentReason.Other && line.Note.Clean() is not { Length: >= 10 }, prefix + "note", "INVENTORY.REASON_REQUIRED");
            var draft = line.ReasonCode == AdjustmentReason.Reclassification
                ? Reclassified(errors, prefix, context, line, batches)
                : line.BatchId is { } batchId ? Corrected(errors, prefix, line, batches.GetValueOrDefault(batchId)) : Found(errors, prefix, context, line, medicines);
            if (draft is not null)
            {
                lines.Add(draft with { PackSize = medicines[draft.MedicineId].PackSize, ReasonCode = line.ReasonCode, Note = line.Note.Clean() });
            }
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<StockDocumentView>.Failure(invalid);
        }

        return await documents.SaveDraftAsync(actor, branchId, DocumentType.Adjustment, id, ifMatch, input.Note.Clean(), null, lines, context, ct,
            actor.Can(BatchCorrection.PricePermission) ? null : s => CheckPricesAsync(s, actor, id, lines));
    }

    /// <summary>
    /// For a user who may not change prices (BR-04-036). A price that the draft already has for the same batch was entered by
    /// somebody who may, so it stays; that is also why submitting the draft does not ask again.
    /// </summary>
    internal static async Task<Error?> CheckPricesAsync(DbSession s, Actor actor, Guid? id, List<DocumentLine> lines, string field = "newBatch.sellingPriceOverride")
    {
        static (Guid, string?, DateOnly?, decimal?) PriceOf(DocumentLine l) => (l.MedicineId, l.BatchNumber, l.ExpiryDate, l.SellingPriceOverride);
        var entered = id is null ? [] : (await StockDocuments.LinesAsync(s, actor.OrganizationId, id.Value)).Where(l => l.BatchId is null).Select(PriceOf).ToHashSet();
        var denied = InventoryErrors.PriceNotPermitted;
        var wrong = lines.Index().Where(l => l.Item.SellingPriceOverride is not null && !entered.Contains(PriceOf(l.Item))).ToDictionary(l => $"lines[{l.Index}].{field}", _ => new[] { denied.Code });
        return wrong.Count == 0 ? null : denied with { FieldErrors = wrong };
    }

    public async Task<Result<StockDocumentView>> SaveWriteOffAsync(Actor actor, Guid branchId, Guid? id, WriteOffInput input, string? ifMatch, CancellationToken ct)
    {
        var inputs = (input.Lines ?? []).OfType<WriteOffLineInput>().ToList();
        var errors = StartCheck(input.Note, inputs.Select(l => l.BatchId).ToList());
        errors.AddIf(input.Type is not ("Damaged" or "Expired"), "type", "COMMON.INVALID_ENUM");
        for (var i = 0; i < inputs.Count; i++)
        {
            errors.AddIf(inputs[i].BatchId is null, $"lines[{i}].batchId", "COMMON.REQUIRED");
            errors.Quantity($"lines[{i}].quantity", inputs[i].Quantity);
            errors.AddIf(inputs[i].Note?.Trim().Length > 500, $"lines[{i}].note", "COMMON.MAX_LENGTH");
            errors.AddIf(input.Type == "Damaged" && inputs[i].Note.Clean() is not { Length: >= 10 }, $"lines[{i}].note", "INVENTORY.REASON_REQUIRED");
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        var batches = await ReadBatchesAsync(context, inputs.Select(l => l.BatchId), ct);
        for (var i = 0; i < inputs.Count; i++)
        {
            errors.AddIf(inputs[i].BatchId is { } batchId && !batches.ContainsKey(batchId), $"lines[{i}].batchId", "COMMON.NOT_FOUND");
        }

        if (errors.ToError() is { } invalid)
        {
            return Result<StockDocumentView>.Failure(invalid);
        }

        if (input.Type == "Expired" && batches.Values.FirstOrDefault(b => b.ExpiryDate > context.BusinessDate) is { } fresh)
        {
            return Result<StockDocumentView>.Failure(InventoryErrors.WriteOffNotExpired(fresh.Id));
        }

        return await SaveWriteOffAsync(actor, branchId, id, ifMatch, input.Note.Clean(), input.Type!, [.. inputs.Select(l => (batches[l.BatchId!.Value], l.Quantity!.Value, l.Note.Clean()))], context, ct);
    }

    /// <summary>A draft with everything that has expired and is still in stock (FR-04-040); at most 500 batches, the oldest first.</summary>
    public async Task<Result<StockDocumentView>> PrefillExpiredAsync(Actor actor, Guid branchId, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        List<BatchStock> expired;
        await using (var s = await db.OpenAsync(ct))
        {
            expired = await s.QueryAsync(StockLedger.SelectStock + " AND b.expiry_date <= @today AND l.on_hand > l.reserved ORDER BY b.expiry_date, b.id LIMIT @max", StockLedger.MapStock,
                ("o", actor.OrganizationId), ("b", branchId), ("today", context.BusinessDate), ("max", MaxLines));
        }

        return expired.Count == 0
            ? Result<StockDocumentView>.Failure(InventoryErrors.NothingExpired)
            : await SaveWriteOffAsync(actor, branchId, null, null, null, "Expired", [.. expired.Select(b => (b.Facts, b.Available, (string?)null))], context, ct);
    }

    private async Task<Result<StockDocumentView>> SaveWriteOffAsync(Actor actor, Guid branchId, Guid? id, string? ifMatch, string? note, string type, IReadOnlyList<(BatchFacts Batch, int Quantity, string? Note)> lines, StockContext context, CancellationToken ct)
    {
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. lines.Select(l => l.Batch.MedicineId).Distinct()], null, ct);
        return await documents.SaveDraftAsync(actor, branchId, DocumentType.WriteOff, id, ifMatch, note, type, [.. lines.Select(l => new DocumentLine
        {
            MedicineId = l.Batch.MedicineId,
            Direction = Direction.Decrease,
            BatchId = l.Batch.Id,
            PackSize = medicines[l.Batch.MedicineId].PackSize,
            Quantity = l.Quantity,
            Note = l.Note,
        })], context, ct);
    }

    private static DocumentLine? Corrected(FieldErrors errors, string prefix, AdjustmentLineInput line, BatchFacts? batch)
    {
        errors.AddIf(batch is null, prefix + "batchId", "COMMON.NOT_FOUND");
        errors.AddIf(line.Direction is not (Direction.Increase or Direction.Decrease), prefix + "direction", "COMMON.INVALID_ENUM");
        errors.AddIf(line.NewBatch is not null, prefix + "newBatch", "INVENTORY.DOCUMENT_LINES_INVALID");
        return batch is null ? null : new DocumentLine { MedicineId = batch.MedicineId, Direction = line.Direction ?? "", BatchId = batch.Id, PackSize = 1, Quantity = line.Quantity ?? 1 };
    }

    private static DocumentLine? Found(FieldErrors errors, string prefix, StockContext context, AdjustmentLineInput line, IReadOnlyDictionary<Guid, CatalogMedicine> medicines)
    {
        errors.AddIf(line.NewBatch is null, prefix + "batchId", "COMMON.REQUIRED");
        errors.AddIf(line.Direction is not (null or Direction.Increase), prefix + "direction", "COMMON.INVALID_ENUM");
        if (line.NewBatch is not { } found)
        {
            return null;
        }

        var medicine = medicines.GetValueOrDefault(found.MedicineId ?? Guid.Empty);
        var draft = OpeningBalanceService.Line(errors, prefix + "newBatch.", context, found.MedicineId ?? Guid.Empty, medicine, found.BatchNumber, BatchFormat.ParseExpiry(found.Expiry),
            found.UnitCost ?? medicine?.LastPurchaseCost ?? 0, line.Quantity ?? 1, found.SellingPriceOverride);
        return medicine is null ? null : draft;
    }

    private static DocumentLine? Reclassified(FieldErrors errors, string prefix, StockContext context, AdjustmentLineInput line, IReadOnlyDictionary<Guid, BatchFacts> batches)
    {
        if (line.BatchId is not { } batchId || !batches.TryGetValue(batchId, out var batch))
        {
            errors.AddIf(true, prefix + "batchId", line.BatchId is null ? "COMMON.REQUIRED" : "COMMON.NOT_FOUND");
            return null;
        }

        var number = line.NewBatch?.BatchNumber.Clean() is { } typed ? BatchFormat.NormalizeNumber(typed) : batch.BatchNumber;
        var expiry = line.NewBatch?.Expiry.Clean() is { } text ? BatchFormat.ParseExpiry(text) : batch.ExpiryDate;
        errors.Batch(prefix + "newBatch.", number, expiry, batch.UnitCost, context, allowExpired: true);
        errors.AddIf((number == batch.BatchNumber && expiry == batch.ExpiryDate) || (line.NewBatch?.MedicineId is { } medicine && medicine != batch.MedicineId), prefix + "newBatch", InventoryErrors.ReclassificationInvalid.Code);
        return new DocumentLine { MedicineId = batch.MedicineId, Direction = Direction.Reclassify, BatchId = batch.Id, BatchNumber = number, ExpiryDate = expiry, PackSize = 1, Quantity = line.Quantity ?? 1 };
    }

    /// <summary>VR-04-012: 1 to 500 lines, and each batch at most once.</summary>
    private static FieldErrors StartCheck(string? note, List<Guid?> batchIds)
    {
        var errors = new FieldErrors();
        errors.AddIf(note?.Trim().Length > 1000, "note", "COMMON.MAX_LENGTH");
        errors.AddIf(batchIds.Count is < 1 or > MaxLines, "lines", "INVENTORY.DOCUMENT_LINES_INVALID");
        for (var i = 0; i < batchIds.Count; i++)
        {
            errors.AddIf(batchIds[i] is not null && batchIds.IndexOf(batchIds[i]) < i, $"lines[{i}].batchId", "INVENTORY.DOCUMENT_LINES_INVALID");
        }

        return errors;
    }

    private async Task<IReadOnlyDictionary<Guid, BatchFacts>> ReadBatchesAsync(StockContext context, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return (await s.QueryAsync(StockLedger.SelectStock + " AND b.id = ANY(@ids)", StockLedger.MapStock,
            ("o", context.OrganizationId), ("b", context.BranchId), ("ids", ids.OfType<Guid>().Distinct().ToArray()))).ToDictionary(b => b.Facts.Id, b => b.Facts);
    }
}
