using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Orders;
using Pharmacy.Modules.Procurement.Infrastructure.Invoices;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <summary>
/// Posts a goods receipt to stock and reverses it (US-05-06, US-05-07). Each is one transaction that runs at most once per
/// key. Lock order: idempotency record, receipt and supplier, purchase order, medicines and balances (Inventory), document number.
/// </summary>
public sealed class ReceiptPostingService(Db db, ISettingsReader settings, IInventoryLedger ledger, ICatalogPurchaseCosts costs, IDocumentNumbers numbers, ReceiptReader reader, IDomainEventPublisher events)
{
    private const string OverridePermission = "procurement.receipts.override-shelf-life";

    /// <param name="ifMatch">Optional: refuses the posting when the draft was edited after the user saw it.</param>
    public async Task<Result<ReceiptView>> PostAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var rules = await ReceiptRules.LoadAsync(settings, actor, branchId, ct);
        var context = await ledger.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var receipt = await reader.LockAsync(s, actor, branchId, id);
            var refused = receipt is null ? ReceiptErrors.NotFound
                : receipt.Status != "Draft" ? ReceiptErrors.NotDraft
                : ifMatch is not null && receipt.Etag != ifMatch ? Errors.Concurrency
                : ReceiptChecks.Blocking(receipt, rules, context.BusinessDate);
            if (refused is not null)
            {
                return Result<ReceiptView>.Failure(refused);
            }

            var shortDated = ReceiptChecks.ShortDated(receipt!, rules, context.BusinessDate);
            if (CheckOverride(actor, shortDated) is { } notAllowed)
            {
                return Result<ReceiptView>.Failure(notAllowed);
            }

            var received = await ledger.ReceiveAsync(s.Transaction!, context, id,
                [.. receipt!.Lines.Select(l => new InboundLine(l.Id, l.Medicine.Id, l.PackSize, l.BatchNumber, l.ExpiryDate, l.EffectiveUnitCost, l.ReceivedBaseUnits, receipt.Supplier.Id))], s.Ct);
            if (received.Failure is not null)
            {
                return Result<ReceiptView>.Failure(received.Failure.Code == "INVENTORY.BATCH_QUARANTINED" ? Quarantined(receipt, received.Failure) : ToError(received.Failure));
            }

            // The last line of a medicine that was paid for gives its purchase cost; free goods say nothing about it (FR-05-019).
            await costs.RecordAsync(s.Transaction!, actor.OrganizationId, context.At,
                receipt.Lines.Where(l => l.EffectiveUnitCost > 0).GroupBy(l => l.Medicine.Id).ToDictionary(g => g.Key, g => g.Last().EffectiveUnitCost), s.Ct);
            await OrderReceiving.CountAsync(s, actor, receipt, reversed: false, context.At);
            await SavePostedLinesAsync(s, actor, receipt, received.BatchIds, shortDated, context.BusinessDate);
            if (shortDated.Count > 0)
            {
                await s.AuditAsync(actor, "PROCUREMENT.SHELF_LIFE_OVERRIDDEN", "GoodsReceipt", id, after: new
                {
                    lines = shortDated.Select(l => (Short: l, Line: receipt.Lines[l.Line])).Select(l => new
                    {
                        l.Short.LineId, medicineId = l.Line.Medicine.Id, l.Line.BatchNumber, l.Line.ExpiryDate, l.Short.RemainingDays, l.Short.MinimumDays, reason = l.Line.ShelfLifeOverrideReason,
                    }),
                }, branchId: branchId);
            }

            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, context.BranchCode, "RCV", context.BusinessDate.Year, s.Ct);
            await s.ExecuteAsync("""
                UPDATE procurement.goods_receipts SET status = 'Posted', number = @number, business_date = @date, posted_at = @at, posted_by = @u, updated_at = @at, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("number", number), ("date", context.BusinessDate), ("at", context.At), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PROCUREMENT.RECEIPT_POSTED", "GoodsReceipt", id, after: Summary(receipt, number), branchId: branchId);
            if (receipt.PurchaseOrder is { } order)
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, NotificationType.PurchaseOrderReceived,
                    new Dictionary<string, object?> { ["orderNumber"] = order.Number, ["receiptNumber"] = number, ["supplierName"] = receipt.Supplier.NameAr ?? receipt.Supplier.NameEn },
                    "PurchaseOrder", order.Id, EventKey: id.ToString(), ExceptUserIds: [actor.UserId]), s.Ct);
            }

            return Result<ReceiptView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>Takes the whole receipt back, as long as its batches still hold the received quantities (BR-05-012). The last purchase cost stays.</summary>
    public async Task<Result<ReceiptView>> ReverseAsync(Actor actor, Guid branchId, Guid id, string? reason, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var clean = Text.Clean(reason);
        if (clean is not { Length: >= 10 and <= 500 })
        {
            return Result<ReceiptView>.Failure(Errors.Validation(("reason", "PROCUREMENT.REASON_REQUIRED")));
        }

        var context = await ledger.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var receipt = await reader.LockAsync(s, actor, branchId, id);
            if (receipt is not { Status: "Posted" })
            {
                return Result<ReceiptView>.Failure(receipt is null ? ReceiptErrors.NotFound : ReceiptErrors.NotPosted);
            }

            if (await InvoiceSource.IsInvoicedAsync(s, actor.OrganizationId, id))
            {
                return Result<ReceiptView>.Failure(ReceiptErrors.Invoiced);
            }

            var failure = await ledger.IssueAsync(s.Transaction!, context, StockIssue.ReceiptReversal, id, [.. receipt.Lines.Select(l => new BatchQuantity(l.BatchId!.Value, l.ReceivedBaseUnits, l.Id))], s.Ct);
            if (failure is not null)
            {
                return Result<ReceiptView>.Failure(failure.Code == "INVENTORY.INSUFFICIENT_STOCK" ? QuantityConsumed(receipt, failure) : ToError(failure));
            }

            await s.ExecuteAsync("""
                UPDATE procurement.goods_receipts SET status = 'Reversed', reversed_at = @at, reversed_by = @u, reversal_reason = @reason, updated_at = @at, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("at", context.At), ("u", actor.UserId), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
            await OrderReceiving.CountAsync(s, actor, receipt, reversed: true, context.At);
            await s.AuditAsync(actor, "PROCUREMENT.RECEIPT_REVERSED", "GoodsReceipt", id, before: Summary(receipt, receipt.Number!), after: new { status = "Reversed", reason = clean }, branchId: branchId);
            return Result<ReceiptView>.Success((await reader.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    /// <summary>The permission of the user who posts counts, not that of the user who typed the reason (US-05-05).</summary>
    private static Error? CheckOverride(Actor actor, IReadOnlyList<ShortShelfLife> shortDated)
        => shortDated.Any(l => !l.HasReason) ? ReceiptErrors.ShelfLifeBelowMinimum(shortDated)
            : shortDated.Count > 0 && !actor.Can(OverridePermission) ? ReceiptErrors.ShelfLifeOverrideNotPermitted
            : null;

    private static Task<int> SavePostedLinesAsync(DbSession s, Actor actor, ReceiptView receipt, IReadOnlyList<Guid> batchIds, IReadOnlyList<ShortShelfLife> overridden, DateOnly businessDate)
        => s.ExecuteAsync("""
            UPDATE procurement.goods_receipt_lines l SET batch_id = n.batch, remaining_shelf_life_days = n.days, shelf_life_override_by = CASE WHEN l.id = ANY(@overridden) THEN @u END
            FROM unnest(@ids, @batches, @days) AS n (id, batch, days)
            WHERE l.organization_id = @o AND l.id = n.id
            """, ("o", actor.OrganizationId), ("u", actor.UserId), ("overridden", overridden.Select(l => l.LineId).ToArray()), ("ids", receipt.Lines.Select(l => l.Id).ToArray()),
            ("batches", batchIds.ToArray()), ("days", receipt.Lines.Select(l => ShelfLife.RemainingDays(l.ExpiryDate, businessDate)).ToArray()));

    /// <summary>Names the lines instead of the batches. Inventory reports the first batch that has too little.</summary>
    private static Error QuantityConsumed(ReceiptView receipt, StockFailure failure)
    {
        var shortages = JsonSerializer.SerializeToElement(failure.Extensions!["shortages"]).EnumerateArray().Select(shortage =>
        {
            var (batchId, required) = (shortage.GetProperty("batchId").GetGuid(), shortage.GetProperty("requested").GetInt32());
            var line = receipt.Lines.Last(l => l.BatchId == batchId && l.ReceivedBaseUnits == required);
            return new { lineId = line.Id, batchId, required, available = shortage.GetProperty("sellable").GetInt32() };
        });
        return ReceiptErrors.QuantityConsumed([.. shortages]);
    }

    /// <summary>Names every line whose batch number is in quarantine (US-05-06-AC3).</summary>
    private static Error Quarantined(ReceiptView receipt, StockFailure failure)
    {
        var blocked = JsonSerializer.SerializeToElement(failure.Extensions!["batches"]).EnumerateArray().Select(b => (b.GetProperty("medicineId").GetGuid(), b.GetProperty("batchNumber").GetString())).ToHashSet();
        return ReceiptErrors.Combine([.. receipt.Lines.Index().Where(l => blocked.Contains((l.Item.Medicine.Id, BatchFormat.NormalizeNumber(l.Item.BatchNumber)))).Select(l => ($"lines[{l.Index}].batchNumber", ReceiptErrors.BatchQuarantined))])!;
    }

    private static object Summary(ReceiptView receipt, string number) => new { number, supplierId = receipt.Supplier.Id, purchaseOrder = receipt.PurchaseOrder?.Number, lineCount = receipt.Lines.Count, receipt.TotalNetAmount };

    private static Error ToError(StockFailure failure) => new(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind.ToString()), failure.FieldErrors, failure.Extensions);
}
