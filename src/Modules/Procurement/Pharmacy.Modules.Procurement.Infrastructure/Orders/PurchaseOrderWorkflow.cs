using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <summary>
/// Submits, approves, rejects, cancels and closes purchase orders (US-05-10, US-05-11). Each step is possible in one state
/// only, so a repeated request changes nothing. Every step takes the ETag that the user saw, optionally.
/// </summary>
public sealed class PurchaseOrderWorkflow(Db db, TimeProvider clock, ISettingsReader settings, IDomainEventPublisher events, PurchaseOrderReader reader)
{
    /// <summary>Approves the order at once when its total is not above the threshold of the branch; otherwise an approver decides.</summary>
    public async Task<Result<PurchaseOrderView>> SubmitAsync(Actor actor, Guid branchId, Guid id, bool acknowledgeCreditLimit, string? ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var threshold = await settings.GetAsync(PharmacySettings.PurchaseOrderApprovalThreshold, actor.OrganizationId, branchId, ct);
        var warnsOnly = await settings.GetAsync(PharmacySettings.SupplierCreditLimitMode, actor.OrganizationId, branchId, ct) == "Warn";
        return await ChangeAsync(actor, branchId, id, ifMatch, o => o.Status != "Draft" ? PurchaseOrderErrors.InvalidTransition(o.Status) : o.Lines.Count == 0 ? PurchaseOrderErrors.NoLines : null, async (s, order) =>
        {
            // Orders of one supplier are checked one after the other; two at the same moment could exceed the limit together.
            var supplier = (await SupplierService.LockAsync(s, actor.OrganizationId, order.Supplier.Id))!;
            var refused = supplier.Status != "Active" ? ReceiptErrors.SupplierInactive
                : ReceiptErrors.Combine([.. order.Lines.Index().Where(l => !l.Item.Medicine.IsActive).Select(l => ($"lines[{l.Index}].medicineId", ReceiptErrors.MedicineInactive))]);
            if (refused is not null)
            {
                return refused;
            }

            var exceeded = supplier.CreditLimit is { } limit ? await CheckCreditAsync(s, actor, order, limit) : null;
            if (exceeded is not null && !(warnsOnly && acknowledgeCreditLimit))
            {
                return PurchaseOrderErrors.CreditLimit(warnsOnly, actor.Can("procurement.supplier-ledger.read") ? exceeded : null);
            }

            var approved = order.TotalAmount <= threshold;
            await s.ExecuteAsync("""
                UPDATE procurement.purchase_orders SET status = @status, submitted_at = @now, submitted_by = @u, credit_limit_acknowledged_by = @acknowledged, approval_mode = @mode, approved_at = @approvedAt,
                    rejected_at = NULL, rejected_by = NULL, rejection_reason = NULL, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("status", approved ? "Approved" : "Submitted"), ("now", clock.GetUtcNow()), ("u", actor.UserId), ("acknowledged", exceeded is null ? null : actor.UserId),
                ("mode", approved ? "BelowThreshold" : null), ("approvedAt", approved ? clock.GetUtcNow() : null), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PROCUREMENT.PO_SUBMITTED", "PurchaseOrder", id, after: new
            {
                order.Number, supplierId = order.Supplier.Id, lineCount = order.Lines.Count, order.TotalAmount, creditLimitAcknowledged = exceeded is not null,
            }, branchId: branchId);
            if (approved)
            {
                await s.AuditAsync(actor, "PROCUREMENT.PO_APPROVED", "PurchaseOrder", id, after: new { order.Number, order.TotalAmount, approvalMode = "BelowThreshold", threshold }, branchId: branchId);
            }
            else
            {
                await NotifyAsync(s, actor, branchId, order, NotificationType.PurchaseOrderPendingApproval, null, ("userName", actor.FullName), ("supplierName", order.Supplier.NameAr ?? order.Supplier.NameEn));
            }

            return null;
        }, ct);
    }

    /// <summary>Whoever wrote or submitted any of it needs somebody else to approve it (FR-05-028, BR-G-28).</summary>
    public Task<Result<PurchaseOrderView>> ApproveAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, CancellationToken ct)
        => ChangeAsync(actor, branchId, id, ifMatch,
            o => o.Status != "Submitted" ? PurchaseOrderErrors.InvalidTransition(o.Status)
                : actor.UserId == o.CreatedBy || actor.UserId == o.SubmittedBy || o.EditedBy.Contains(actor.UserId) ? PurchaseOrderErrors.SelfApproval : null,
            async (s, order) =>
            {
                await s.ExecuteAsync("""
                    UPDATE procurement.purchase_orders SET status = 'Approved', approval_mode = 'Manual', approved_at = @now, approved_by = @u, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id
                    """, ("now", clock.GetUtcNow()), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
                await s.AuditAsync(actor, "PROCUREMENT.PO_APPROVED", "PurchaseOrder", id, after: new { order.Number, order.TotalAmount, approvalMode = "Manual", order.SubmittedBy }, branchId: branchId);
                await NotifyAsync(s, actor, branchId, order, NotificationType.PurchaseOrderApproved, order.SubmittedBy);
                return null;
            }, ct);

    /// <summary>Sends the order back to its writer as a draft (FR-05-029).</summary>
    public Task<Result<PurchaseOrderView>> RejectAsync(Actor actor, Guid branchId, Guid id, string? reason, string? ifMatch, CancellationToken ct)
        => WithReasonAsync(reason, clean => ChangeAsync(actor, branchId, id, ifMatch, o => o.Status != "Submitted" ? PurchaseOrderErrors.InvalidTransition(o.Status) : null, async (s, order) =>
        {
            await s.ExecuteAsync("""
                UPDATE procurement.purchase_orders SET status = 'Draft', submitted_at = NULL, submitted_by = NULL, credit_limit_acknowledged_by = NULL, rejected_at = @now, rejected_by = @u, rejection_reason = @reason,
                    updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("now", clock.GetUtcNow()), ("u", actor.UserId), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PROCUREMENT.PO_REJECTED", "PurchaseOrder", id, after: new { order.Number, order.TotalAmount, order.SubmittedBy, reason = clean }, branchId: branchId);
            await NotifyAsync(s, actor, branchId, order, NotificationType.PurchaseOrderRejected, order.SubmittedBy, ("reason", clean));
            return null;
        }, ct));

    /// <summary>Only while nothing was received (FR-05-031); afterwards the order can be closed.</summary>
    public Task<Result<PurchaseOrderView>> CancelAsync(Actor actor, Guid branchId, Guid id, string? reason, string? ifMatch, CancellationToken ct)
        => WithReasonAsync(reason, clean => ChangeAsync(actor, branchId, id, ifMatch,
            // The state follows from the posted receipts, so there are some in exactly these two.
            o => o.Status is "PartiallyReceived" or "Received" ? PurchaseOrderErrors.HasReceipts : o.Status is "Closed" or "Cancelled" ? PurchaseOrderErrors.InvalidTransition(o.Status) : null,
            async (s, order) =>
            {
                await s.ExecuteAsync("""
                    UPDATE procurement.purchase_orders SET status = 'Cancelled', cancelled_at = @now, cancelled_by = @u, cancellation_reason = @reason, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id
                    """, ("now", clock.GetUtcNow()), ("u", actor.UserId), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
                await s.AuditAsync(actor, "PROCUREMENT.PO_CANCELLED", "PurchaseOrder", id, new { order.Status }, new { status = "Cancelled", order.Number, order.TotalAmount, reason = clean }, branchId);
                await NotifyAsync(s, actor, branchId, order, NotificationType.PurchaseOrderCancelled, order.SubmittedBy ?? order.CreatedBy, ("reason", clean));
                return null;
            }, ct));

    /// <summary>Nothing more is received for the order. Packs that are still missing need a reason (FR-05-032).</summary>
    public async Task<Result<PurchaseOrderView>> CloseAsync(Actor actor, Guid branchId, Guid id, string? reason, string? ifMatch, CancellationToken ct)
    {
        var clean = Text.Clean(reason);
        var noReason = Errors.Validation(("reason", "PROCUREMENT.REASON_REQUIRED"));
        return clean is { Length: < 10 or > 500 }
            ? Result<PurchaseOrderView>.Failure(noReason)
            : await ChangeAsync(actor, branchId, id, ifMatch,
                o => o.Status is not ("PartiallyReceived" or "Received") ? PurchaseOrderErrors.InvalidTransition(o.Status) : o.Status == "PartiallyReceived" && clean is null ? noReason : null,
                async (s, order) =>
                {
                    await s.ExecuteAsync("""
                        UPDATE procurement.purchase_orders SET status = 'Closed', closed_at = @now, closed_by = @u, close_reason = @reason, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id
                        """, ("now", clock.GetUtcNow()), ("u", actor.UserId), ("reason", clean), ("o", actor.OrganizationId), ("id", id));
                    await s.AuditAsync(actor, "PROCUREMENT.PO_CLOSED", "PurchaseOrder", id, new { order.Status },
                        new { status = "Closed", order.Number, outstandingPacks = order.Lines.Sum(l => l.OutstandingPacks), reason = clean }, branchId);
                    await NotifyAsync(s, actor, branchId, order, NotificationType.PurchaseOrderClosed, order.SubmittedBy);
                    return null;
                }, ct);
    }

    /// <summary>One step of one order: locks it, checks whether the step is possible, and answers with the order after it.</summary>
    private Task<Result<PurchaseOrderView>> ChangeAsync(
        Actor actor, Guid branchId, Guid id, string? ifMatch, Func<PurchaseOrderView, Error?> check, Func<DbSession, PurchaseOrderView, Task<Error?>> change, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var order = await reader.LockAsync(s, actor, branchId, id);
            var refused = order is null ? PurchaseOrderErrors.NotFound
                : check(order) ?? (ifMatch is not null && ifMatch != order.Etag ? Errors.Concurrency : await change(s, order));
            return refused is null
                ? Result<PurchaseOrderView>.Success((await reader.ReadAsync(s, actor, branchId, id))!)
                : Result<PurchaseOrderView>.Failure(refused);
        }, ct);

    private static Task<Result<PurchaseOrderView>> WithReasonAsync(string? reason, Func<string, Task<Result<PurchaseOrderView>>> change)
        => Text.Clean(reason) is { Length: >= 10 and <= 500 } clean ? change(clean) : Task.FromResult(Result<PurchaseOrderView>.Failure(Errors.Validation(("reason", "PROCUREMENT.REASON_REQUIRED"))));

    /// <summary>The credit limit is that of the whole organization, so all branches count. Null when the order stays within it.</summary>
    private static async Task<CreditCheck?> CheckCreditAsync(DbSession s, Actor actor, PurchaseOrderView order, decimal limit)
    {
        var balance = await SupplierLedger.BalanceAsync(s, actor.OrganizationId, order.Supplier.Id, null);
        var open = await s.ScalarAsync<decimal>("""
            SELECT COALESCE(sum(round(greatest(l.ordered_packs - l.received_paid_packs, 0) * l.expected_unit_cost_per_pack, 2)), 0)
            FROM procurement.purchase_orders p JOIN procurement.purchase_order_lines l ON l.organization_id = p.organization_id AND l.purchase_order_id = p.id
            WHERE p.organization_id = @o AND p.supplier_id = @supplier AND p.status IN ('Approved', 'PartiallyReceived')
            """, ("o", actor.OrganizationId), ("supplier", order.Supplier.Id));
        var projected = balance + open + order.TotalAmount;
        return projected > limit ? new CreditCheck(balance, open, order.TotalAmount, projected, limit) : null;
    }

    /// <param name="recipient">Null: everybody who may approve. Nobody is told about what they did themselves.</param>
    private Task NotifyAsync(DbSession s, Actor actor, Guid branchId, PurchaseOrderView order, string type, Guid? recipient, params (string Name, object? Value)[] more)
    {
        if (recipient == actor.UserId)
        {
            return Task.CompletedTask;
        }

        var parameters = more.Append(("orderNumber", order.Number)).Append(("amount", order.TotalAmount)).ToDictionary(p => p.Item1, p => p.Item2);
        return events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, type, parameters, "PurchaseOrder", order.Id, RecipientUserId: recipient,
            EventKey: type == NotificationType.PurchaseOrderApproved ? order.Id.ToString() : null), s.Ct); // the only step that an order takes once and that others wait for
    }
}
