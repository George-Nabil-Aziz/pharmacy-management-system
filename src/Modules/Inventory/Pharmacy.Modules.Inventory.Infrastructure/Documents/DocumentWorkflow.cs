using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

/// <summary>Submits, approves and rejects adjustments and write-offs (US-04-11, US-04-12, US-04-13).</summary>
public sealed class DocumentWorkflow(Db db, StockContexts contexts, ISettingsReader settings, ICatalogQueries catalog, IMedicineLocks medicineLocks, DocumentPosting posting, IDocumentNumbers numbers, IDomainEventPublisher events)
{
    /// <summary>Posts the draft, or leaves it for approval when its value, a controlled medicine or what the lines do requires that.</summary>
    /// <param name="ifMatch">Optional: refuses the document when the draft was edited after the user saw it.</param>
    public async Task<Result<StockDocumentView>> SubmitAsync(Actor actor, Guid branchId, string type, Guid id, string? ifMatch, IdempotentRequest request, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        var threshold = await settings.GetAsync(PharmacySettings.AdjustmentApprovalThresholdAmount, actor.OrganizationId, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var document = await StockDocuments.FindAsync(s, actor, branchId, type, id, forUpdate: true);
            if ((document is null ? InventoryErrors.NotFound
                : document.Status != DocumentStatus.Draft ? InventoryErrors.InvalidTransition(document.Status)
                : ifMatch is not null && ifMatch != document.Etag ? Errors.Concurrency : null) is { } refused)
            {
                return Result<StockDocumentView>.Failure(refused);
            }

            var lines = await StockDocuments.LinesAsync(s, actor.OrganizationId, id);
            var inbound = lines.Where(l => l.Direction != Direction.Decrease).Select(l => l.MedicineId).Distinct().ToList();
            if (inbound.Count > 0)
            {
                // As the posting does. From here on neither the last purchase costs nor the expiry dates change.
                await medicineLocks.LockAsync(s.Transaction!, actor.OrganizationId, inbound, s.Ct);
            }

            var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. lines.Select(l => l.MedicineId).Distinct()], s.Transaction, s.Ct);
            var value = Approval.ValueOf(lines.SelectMany(l => Enumerable.Repeat((l.Quantity, l.UnitCost!.Value), l.Direction == Direction.Reclassify ? 2 : 1))); // out of one batch and into another
            var pending = Approval.IsRequired(value, threshold, medicines.Values.Any(m => m.IsControlled))
                || lines.Any(l => l.BatchId is null && Approval.IsDoubtfulCost(l.UnitCost!.Value, medicines[l.MedicineId].LastPurchaseCost))
                || await MakesBlockedStockSellableAsync(s, context, lines);
            if ((pending ? await CheckOnlyAsync(s, context, document!, lines) : await posting.PostAsync(s, context, document!, lines)) is { } error)
            {
                return Result<StockDocumentView>.Failure(error);
            }

            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, context.BranchCode, type == DocumentType.WriteOff ? "WOF" : "ADJ", context.BusinessDate.Year, s.Ct);
            await s.ExecuteAsync("UPDATE inventory.stock_documents SET status = @status, number = @number, value_amount = @value, submitted_at = @at, submitted_by = @u WHERE organization_id = @o AND id = @id",
                ("status", pending ? DocumentStatus.PendingApproval : DocumentStatus.Posted), ("number", number), ("value", value), ("at", context.At.UtcDateTime), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, (type == DocumentType.WriteOff, pending) switch
            {
                (true, true) => "INVENTORY.WRITE_OFF_SUBMITTED",
                (true, false) => "INVENTORY.WRITE_OFF_POSTED",
                (false, true) => "INVENTORY.ADJUSTMENT_SUBMITTED",
                (false, false) => "INVENTORY.ADJUSTMENT_POSTED",
            }, type, id, after: Summary(number, value, lines), branchId: branchId);
            if (pending)
            {
                await events.PublishAsync(PendingApproval.Notice(s, actor, branchId, type, id, number, id.ToString(), type == DocumentType.WriteOff ? "inventory.write-offs.approve" : "inventory.adjustments.approve",
                    [actor.UserId, document!.CreatedBy, .. document.EditedBy]), s.Ct);
            }

            return Result<StockDocumentView>.Success((await StockDocuments.FindAsync(s, actor, branchId, type, id))!);
        }, ct);
    }

    /// <summary>Posts a pending document against the stock of this moment. The approver is another person (BR-G-28).</summary>
    public async Task<Result<StockDocumentView>> ApproveAsync(Actor actor, Guid branchId, string type, Guid id, IdempotentRequest request, CancellationToken ct)
    {
        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var document = await StockDocuments.FindAsync(s, actor, branchId, type, id, forUpdate: true);
            if (CheckDecision(actor, document) is { } refused)
            {
                return Result<StockDocumentView>.Failure(refused);
            }

            var lines = await StockDocuments.LinesAsync(s, actor.OrganizationId, id);
            if (await posting.PostAsync(s, context, document!, lines) is { } error)
            {
                return Result<StockDocumentView>.Failure(error);
            }

            await s.ExecuteAsync("UPDATE inventory.stock_documents SET status = 'Posted', approved_at = @at, approved_by = @u WHERE organization_id = @o AND id = @id",
                ("at", context.At.UtcDateTime), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, type == DocumentType.WriteOff ? "INVENTORY.WRITE_OFF_APPROVED" : "INVENTORY.ADJUSTMENT_APPROVED", type, id,
                new { document!.Status, document.SubmittedBy }, Summary(document.Number!, null, lines), branchId);
            return Result<StockDocumentView>.Success((await StockDocuments.FindAsync(s, actor, branchId, type, id))!);
        }, ct);
    }

    public async Task<Result<StockDocumentView>> RejectAsync(Actor actor, Guid branchId, string type, Guid id, string? reason, string? ifMatch, CancellationToken ct)
    {
        var errors = new FieldErrors();
        errors.Reason("reason", reason);
        if (errors.ToError() is { } invalid)
        {
            return Result<StockDocumentView>.Failure(invalid);
        }

        var context = await contexts.CreateAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var document = await StockDocuments.FindAsync(s, actor, branchId, type, id, forUpdate: true);
            if ((CheckDecision(actor, document) ?? (ifMatch is null ? Errors.PreconditionRequired : ifMatch != document!.Etag ? Errors.Concurrency : null)) is { } refused)
            {
                return Result<StockDocumentView>.Failure(refused);
            }

            await s.ExecuteAsync("UPDATE inventory.stock_documents SET status = 'Rejected', rejected_at = @at, rejected_by = @u, rejection_reason = @reason WHERE organization_id = @o AND id = @id",
                ("at", context.At.UtcDateTime), ("u", actor.UserId), ("reason", reason.Clean()), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, type == DocumentType.WriteOff ? "INVENTORY.WRITE_OFF_REJECTED" : "INVENTORY.ADJUSTMENT_REJECTED", type, id,
                new { document!.Status, document.SubmittedBy }, new { status = DocumentStatus.Rejected, document.Number, reason = reason.Clean() }, branchId);
            return Result<StockDocumentView>.Success((await StockDocuments.FindAsync(s, actor, branchId, type, id))!);
        }, ct);
    }

    /// <summary>
    /// Whether a medicine leaves an expired or quarantined batch and enters one that is neither: with a reclassification, or with a
    /// decrease and an increase, which has the same effect (BR-04-035). Out of quarantine, the posting refuses a reclassification.
    /// </summary>
    private static async Task<bool> MakesBlockedStockSellableAsync(DbSession s, StockContext context, IReadOnlyList<DocumentLine> lines)
    {
        // The lines of a reclassification show the date of the batch that gets the stock.
        var blocked = (await s.QueryAsync("SELECT id FROM inventory.batches WHERE organization_id = @o AND id = ANY(@ids) AND (expiry_date <= @today OR quarantined_at IS NOT NULL)", r => r.GetGuid(0),
            ("o", context.OrganizationId), ("ids", lines.Select(l => l.BatchId).OfType<Guid>().ToArray()), ("today", context.BusinessDate))).ToHashSet();
        var leaving = lines.Where(l => l.Direction != Direction.Increase && blocked.Contains(l.BatchId!.Value)).Select(l => l.MedicineId).ToHashSet();
        return lines.Any(l => l.Direction != Direction.Decrease && l.ExpiryDate > context.BusinessDate && leaving.Contains(l.MedicineId)
            && !(l.Direction == Direction.Increase && l.BatchId is { } id && blocked.Contains(id)));
    }

    private static Error? CheckDecision(Actor actor, StockDocumentView? document)
        => document is null ? InventoryErrors.NotFound
            : document.Status != DocumentStatus.PendingApproval ? InventoryErrors.InvalidTransition(document.Status)
            : actor.UserId == document.SubmittedBy || actor.UserId == document.CreatedBy || document.EditedBy.Contains(actor.UserId) ? InventoryErrors.SelfApprovalNotAllowed : null;

    /// <summary>
    /// A document that waits for approval must be possible now, because nobody can edit it any more; the approval checks it again.
    /// It is posted and taken back, so exactly what would refuse the posting refuses the submission.
    /// </summary>
    private async Task<Error?> CheckOnlyAsync(DbSession s, StockContext context, StockDocumentView document, IReadOnlyList<DocumentLine> lines)
    {
        await s.ExecuteAsync("SAVEPOINT trial");
        var error = await posting.PostAsync(s, context, document, lines);
        await s.ExecuteAsync("ROLLBACK TO SAVEPOINT trial");
        return error;
    }

    private static object Summary(string number, decimal? value, IReadOnlyList<DocumentLine> lines)
        => new { number, value, lines = lines.Select(l => new { l.BatchId, l.BatchNumber, l.Direction, l.Quantity, l.ReasonCode, l.Note }) };
}
