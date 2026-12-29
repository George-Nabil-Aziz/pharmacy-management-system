using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <param name="CashSessionId">The user's own open session. Not needed for a return that only waits for an approval.</param>
/// <param name="Refunds">The default when it is missing: cash first. Ignored while the return waits for an approval.</param>
/// <param name="OverrideReason">Why a return after the return window is accepted.</param>
/// <param name="ApprovalOverrideId">The approval of a manager at the POS; without it a return that needs one waits.</param>
/// <param name="RefundMethodOverrideId">The approval to pay more with a method than was paid with it.</param>
public sealed record CreateReturnInput(
    Guid? SaleId, Guid? CashSessionId, IReadOnlyList<ReturnLineInput?>? Lines, string? Reason, IReadOnlyList<Refund?>? Refunds, string? OverrideReason, Guid? ApprovalOverrideId, Guid? RefundMethodOverrideId);

/// <param name="CashSessionId">The approver's own open session: it pays the refund.</param>
/// <param name="Refunds">The default when it is missing: cash first.</param>
public sealed record ApproveReturnInput(Guid? CashSessionId, IReadOnlyList<Refund?>? Refunds);

public sealed record RejectReturnInput(string? Reason);

/// <summary>
/// Returns with their refunds and approvals (US-06-21 to US-06-23). A return is always stored as waiting first; without the need
/// for an approval, or with one from the POS, it is completed in the same transaction.
/// <para>Lock order: idempotency record, sale, cash session, manager overrides, [medicines and batch balances when something is restocked], return number.</para>
/// </summary>
public sealed class SalesReturns(
    Db db, CashLedger cash, ISettingsReader settings, IManagerOverrides overrides, IInventoryLedger inventory, IDocumentNumbers numbers, IDomainEventPublisher events)
{

    private sealed record Settings(int WindowDays, decimal Threshold);

    private sealed record Waiting(string Status, Guid CreatedBy, decimal RefundTotal);

    /// <param name="ApprovedBy">Null when no approval was needed.</param>
    /// <param name="Inspected">Lines that get their disposition at once.</param>
    private sealed record Completion(Guid ReturnId, decimal RefundTotal, IReadOnlyList<Refund?>? Refunds, Guid? ApprovedBy, Guid? ApprovalOverrideId, Guid? RefundMethodOverrideId, IReadOnlyList<InspectedLine> Inspected);

    public async Task<Result<SalesReturnDetail>> CreateAsync(Actor actor, Guid branchId, CreateReturnInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        input = input with { Reason = Text.Clean(input.Reason), OverrideReason = Text.Clean(input.OverrideReason) };
        var errors = new List<(string, string)>();
        if (input.SaleId is null) errors.Add(("saleId", "COMMON.REQUIRED"));
        if (input.Reason is not { Length: >= 5 and <= 250 }) errors.Add(("reason", "SALES.NOTE_INVALID"));
        if (input.OverrideReason is { Length: < 10 or > 250 }) errors.Add(("overrideReason", "SALES.REASON_REQUIRED"));
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : ReturnPlan.Check(input.Lines)) is { } invalid)
        {
            return Refuse(invalid);
        }

        var inspected = input.Lines!.Select((l, i) => (l!.Disposition, Index: i)).Where(l => l.Disposition is not (null or Dispositions.Pending)).ToList();
        if (inspected.Count > 0)
        {
            if (!actor.Can("sales.returns.inspect"))
            {
                return Refuse(SalesErrors.InspectionNotPermitted);
            }

            if (!await settings.GetAsync(PharmacySettings.AllowDirectRestockOnReturn, actor.OrganizationId, null, ct))
            {
                return Refuse(Errors.Validation([.. inspected.Select(l => ($"lines[{l.Index}].disposition", "COMMON.VALUE_INVALID"))]));
            }
        }

        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        var rules = new Settings(
            await settings.GetAsync(PharmacySettings.ReturnWindowDays, actor.OrganizationId, null, ct),
            await settings.GetAsync(PharmacySettings.ReturnApprovalThresholdAmount, actor.OrganizationId, branchId, ct));
        return await db.TransactOnceAsync(request, s => CreateAsync(s, actor, context, rules, input), ct);
    }

    /// <summary>Runs again after a deadlock, so everything it does must be in the session.</summary>
    private async Task<Result<SalesReturnDetail>> CreateAsync(DbSession s, Actor actor, StockContext context, Settings rules, CreateReturnInput input)
    {
        var (returnId, branchId, saleId) = (Guid.CreateVersion7(), context.BranchId, input.SaleId!.Value);
        if (await LockedSale.FindAsync(s, actor, branchId, saleId) is not { } sale)
        {
            return Refuse(SalesErrors.SaleNotFound);
        }

        if (sale.Status is not ("Completed" or "PartiallyReturned"))
        {
            return Refuse(SalesErrors.NotReturnable);
        }

        var planned = ReturnPlan.Create(await ReturnableSale.ReadAsync(s, actor.OrganizationId, saleId), [.. input.Lines!.OfType<ReturnLineInput>()]);
        if (planned.Value is not { } plan)
        {
            return Refuse(planned.Error!);
        }

        var outOfWindow = context.BusinessDate > sale.BusinessDate.AddDays(rules.WindowDays);
        if (outOfWindow && input.OverrideReason is null)
        {
            return Refuse(SalesErrors.ReturnWindowExpired);
        }

        var needsApproval = ReturnRules.ApprovalReasons(plan.RefundTotal, plan.OtherReturnsTotal, rules.Threshold, outOfWindow, plan.HasControlledMedicine).Count > 0;
        var row = new ReturnRow(
            returnId, actor.OrganizationId, branchId, saleId, context.BusinessDate, input.Reason!, outOfWindow, input.OverrideReason, plan.RefundTotal, plan.TaxRefundTotal, context.At, actor.UserId, actor.FullName);
        if (needsApproval && input.ApprovalOverrideId is null)
        {
            // It is inspected after the approval, whatever the user already chose.
            await ReturnRows.InsertAsync(s, actor, context, row, plan);
            await events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, NotificationType.ReturnPendingApproval,
                new Dictionary<string, object?> { ["userName"] = actor.FullName, ["invoiceNumber"] = sale.InvoiceNumber, ["amount"] = plan.RefundTotal }, "SalesReturn", returnId), s.Ct);
            return await ReadAsync(s, actor, branchId, returnId);
        }

        var session = await LockSessionAsync(s, actor, branchId, input.CashSessionId);
        if (!session.IsSuccess)
        {
            return Refuse(session.Error!);
        }

        Guid? approvedBy = null;
        if (needsApproval)
        {
            var approved = await plan.RequiredOverride(saleId).ConsumeAsync(overrides, s, actor, branchId, input.ApprovalOverrideId!.Value, "SalesReturn", returnId);
            if (!approved.IsSuccess)
            {
                return Refuse(approved.Error!);
            }

            approvedBy = approved.Value!.ApprovedByUserId;
        }

        var inspected = await ReturnRows.InsertAsync(s, actor, context, row, plan);
        return await CompleteAsync(s, actor, context, sale, session.Value!, new Completion(returnId, plan.RefundTotal, input.Refunds, approvedBy, needsApproval ? input.ApprovalOverrideId : null, input.RefundMethodOverrideId, inspected));
    }

    /// <summary>Completes a waiting return; the approver pays the refund out of their own drawer (US-06-22-AC3).</summary>
    public async Task<Result<SalesReturnDetail>> ApproveAsync(Actor actor, Guid branchId, Guid returnId, ApproveReturnInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var found = await LockWaitingAsync(s, actor, branchId, returnId);
            if (!found.IsSuccess)
            {
                return Refuse(found.Error!);
            }

            var session = await LockSessionAsync(s, actor, branchId, input.CashSessionId);
            return session.IsSuccess
                ? await CompleteAsync(s, actor, context, found.Value.Sale, session.Value!, new Completion(returnId, found.Value.Return.RefundTotal, input.Refunds, actor.UserId, null, null, []))
                : Refuse(session.Error!);
        }, ct);
    }

    public async Task<Result<SalesReturnDetail>> RejectAsync(Actor actor, Guid branchId, Guid returnId, RejectReturnInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (Text.Clean(input.Reason) is not { Length: >= 10 and <= 250 } reason)
        {
            return Refuse(Errors.Validation(("reason", "SALES.REASON_REQUIRED")));
        }

        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var found = await LockWaitingAsync(s, actor, branchId, returnId);
            if (!found.IsSuccess)
            {
                return Refuse(found.Error!);
            }

            var (sale, waiting) = found.Value;
            await s.ExecuteAsync("UPDATE sales.sales_returns SET status = 'Rejected', rejected_at = @at, rejected_by = @u, rejection_reason = @reason WHERE organization_id = @o AND id = @id",
                ("at", context.At), ("u", actor.UserId), ("reason", reason), ("o", actor.OrganizationId), ("id", returnId));
            await ReturnRows.CountAsync(s, actor.OrganizationId, returnId, returned: false);
            await s.AuditAsync(actor, "SALES.RETURN_REJECTED", "SalesReturn", returnId, after: new { saleId = sale.Id, sale.InvoiceNumber, waiting.RefundTotal, createdBy = waiting.CreatedBy, reason }, branchId: branchId);
            await events.PublishAsync(new NotificationRequested(s.Transaction!, actor.OrganizationId, branchId, NotificationType.ReturnRejected,
                new Dictionary<string, object?> { ["invoiceNumber"] = sale.InvoiceNumber, ["amount"] = waiting.RefundTotal, ["reason"] = reason }, "SalesReturn", returnId, RecipientUserId: waiting.CreatedBy), s.Ct);
            return await ReadAsync(s, actor, branchId, returnId);
        }, ct);
    }

    /// <summary>Pays the refund of a stored, waiting return and completes it. The sale and the session are locked.</summary>
    private async Task<Result<SalesReturnDetail>> CompleteAsync(DbSession s, Actor actor, StockContext context, LockedSale sale, LockedCashSession session, Completion c)
    {
        var branchId = context.BranchId;
        var paid = await RefundsAsync(s, actor, branchId, sale.Id, session, c);
        if (paid.Value is not { } refunds)
        {
            return Refuse(paid.Error!);
        }

        // What was dispensed of a prescription stays dispensed: a return is not undispensing (FR-08-038).
        if (c.Inspected.Count > 0 && await ReturnInspection.ApplyAsync(s, inventory, actor, context, c.ReturnId, c.Inspected, note: null) is { } refused)
        {
            return Refuse(refused);
        }

        RefundRow[] rows = [.. refunds.Lines.Select((r, i) => new RefundRow(
            Guid.CreateVersion7(), actor.OrganizationId, branchId, c.ReturnId, i + 1, r.Method!, r.Amount!.Value, r.TerminalReference, session.Id, refunds.OverrideId, context.At, actor.UserId))];
        await SaleRows.InsertAsync(s, "sales.refunds", rows);
        if (rows.SingleOrDefault(r => r.Method == PaymentRules.Cash) is { } cashRefund)
        {
            await cash.AppendAsync(s, actor, session, new CashMovement(CashMovementType.RefundCash, cashRefund.Amount, "SalesReturn", c.ReturnId, At: context.At));
        }

        // The last lock, and nothing can be refused after it: numbers have no gaps.
        var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, context.BranchCode, "RET", context.BusinessDate.Year, s.Ct);
        await s.ExecuteAsync("""
            UPDATE sales.sales_returns SET status = 'Completed', return_number = @number, business_date = @date, completed_at = @at, cash_session_id = @session,
                approval_override_id = @override, approved_by = @approver, approved_at = CASE WHEN @approver::uuid IS NOT NULL THEN @at END
            WHERE organization_id = @o AND id = @id
            """, ("number", number), ("date", context.BusinessDate), ("at", context.At), ("session", session.Id), ("approver", c.ApprovedBy), ("override", c.ApprovalOverrideId), ("o", actor.OrganizationId), ("id", c.ReturnId));
        await InvoiceSnapshots.StoreReturnAsync(s, context, sale, c.ReturnId, number);
        // Returns that still wait do not make the sale a returned one.
        await s.ExecuteAsync("""
            UPDATE sales.sales SET status = CASE WHEN (SELECT sum(quantity_base_units) FROM sales.sale_lines WHERE organization_id = @o AND sale_id = @id)
                = (SELECT sum(n.quantity_base_units) FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id
                   WHERE t.organization_id = @o AND t.sale_id = @id AND t.status = 'Completed') THEN 'Returned' ELSE 'PartiallyReturned' END
            WHERE organization_id = @o AND id = @id
            """, ("o", actor.OrganizationId), ("id", sale.Id));

        var completed = (await ReturnReader.FindAsync(s, actor.OrganizationId, branchId, c.ReturnId, withCosts: false))!;
        await AuditAsync(s, actor, branchId, completed, rows, refunds, c.ApprovedBy);
        return Result<SalesReturnDetail>.Success(completed);
    }

    /// <param name="OverrideId">The approval for another method, when one was used up.</param>
    private sealed record ApprovedRefunds(IReadOnlyList<Refund> Lines, bool OtherMethod, Guid? OverrideId, Guid? ApprovedBy);

    private async Task<Result<ApprovedRefunds>> RefundsAsync(DbSession s, Actor actor, Guid branchId, Guid saleId, LockedCashSession session, Completion c)
    {
        var (payments, refunded) = await ReturnableSale.PaymentsAsync(s, actor.OrganizationId, saleId);
        var requested = c.Refunds ?? [.. ReturnRules.Suggest(c.RefundTotal, payments, refunded).Select(r => new Refund(r.Method, r.Amount))];
        if (ReturnRules.Check(requested, c.RefundTotal) is { } invalid)
        {
            return Result<ApprovedRefunds>.Failure(invalid);
        }

        Refund[] refunds = [.. requested.OfType<Refund>().Select(r => r.Method == PaymentRules.Card ? r : r with { TerminalReference = null })];
        var otherMethod = ReturnRules.IsOtherMethod(refunds, payments, refunded);
        var (overrideId, approvedBy) = ((Guid?)null, (Guid?)null);
        if (otherMethod && c.ApprovedBy == actor.UserId)
        {
            approvedBy = actor.UserId; // approving a return of somebody else includes the way it is refunded
        }
        else if (otherMethod)
        {
            var required = SaleOverrideRequest.RefundMethod(saleId, refunds);
            if (c.RefundMethodOverrideId is not { } id)
            {
                return Result<ApprovedRefunds>.Failure(required.AddTo(SalesErrors.RefundMethodNotAllowed));
            }

            var approved = await required.ConsumeAsync(overrides, s, actor, branchId, id, "SalesReturn", c.ReturnId);
            if (!approved.IsSuccess)
            {
                return Result<ApprovedRefunds>.Failure(approved.Error!);
            }

            (overrideId, approvedBy) = (id, approved.Value!.ApprovedByUserId);
        }

        var fromDrawer = refunds.Where(r => r.Method == PaymentRules.Cash).Sum(r => r.Amount!.Value);
        return fromDrawer > 0 && fromDrawer > await CashLedger.ExpectedCashAsync(s, actor, session)
            ? Result<ApprovedRefunds>.Failure(SalesErrors.NotEnoughCash)
            : Result<ApprovedRefunds>.Success(new ApprovedRefunds(refunds, otherMethod, overrideId, approvedBy));
    }

    private static async Task AuditAsync(DbSession s, Actor actor, Guid branchId, SalesReturnDetail done, IReadOnlyList<RefundRow> refunds, ApprovedRefunds approved, Guid? approvedBy)
    {
        var document = new { done.ReturnNumber, done.SaleId, done.InvoiceNumber, lines = done.Lines.Count, done.RefundTotal, done.CashSessionId, done.Reason, createdBy = done.CreatedByUserId, approvedBy, done.OverrideReason };
        await s.AuditAsync(actor, "SALES.RETURN_COMPLETED", "SalesReturn", done.Id, after: document, branchId: branchId);
        if (approvedBy is not null)
        {
            await s.AuditAsync(actor, "SALES.RETURN_APPROVED", "SalesReturn", done.Id, after: document, branchId: branchId);
        }

        foreach (var refund in refunds)
        {
            await s.AuditAsync(actor, "SALES.REFUND_ISSUED", "Refund", refund.Id,
                after: new { salesReturnId = done.Id, done.ReturnNumber, refund.Method, refund.Amount, refund.CashSessionId, approved.OtherMethod, methodApprovedBy = approved.ApprovedBy }, branchId: branchId);
        }
    }

    /// <summary>Locks the sale of a return; whatever changes a return does this first. Null when the branch has no such return.</summary>
    internal static async Task<LockedSale?> LockSaleAsync(DbSession s, Actor actor, Guid branchId, Guid returnId)
        => await s.ScalarAsync<Guid?>("SELECT sale_id FROM sales.sales_returns WHERE organization_id = @o AND branch_id = @b AND id = @id", ("o", actor.OrganizationId), ("b", branchId), ("id", returnId)) is { } saleId
            ? await LockedSale.FindAsync(s, actor, branchId, saleId) : null;

    private static async Task<Result<(LockedSale Sale, Waiting Return)>> LockWaitingAsync(DbSession s, Actor actor, Guid branchId, Guid returnId)
    {
        if (await LockSaleAsync(s, actor, branchId, returnId) is not { } sale)
        {
            return Result<(LockedSale, Waiting)>.Failure(SalesErrors.ReturnNotFound);
        }

        // Read after the lock: somebody else may have decided while this request was waiting.
        var found = (await s.FirstAsync("SELECT status, created_by, refund_total FROM sales.sales_returns WHERE organization_id = @o AND id = @id",
            r => new Waiting(r.GetString(0), r.GetGuid(1), r.GetDecimal(2)), ("o", actor.OrganizationId), ("id", returnId)))!;
        return found.Status != "PendingApproval" ? Result<(LockedSale, Waiting)>.Failure(SalesErrors.ReturnNotPending)
            : found.CreatedBy == actor.UserId ? Result<(LockedSale, Waiting)>.Failure(SalesErrors.SelfApprovalNotAllowed)
            : Result<(LockedSale, Waiting)>.Success((sale, found));
    }

    private static async Task<Result<LockedCashSession>> LockSessionAsync(DbSession s, Actor actor, Guid branchId, Guid? sessionId)
        => sessionId is { } id ? await CashLedger.LockOpenAsync(s, actor, branchId, id, ownOnly: true) : Result<LockedCashSession>.Failure(CashLedger.NotOpen);

    private static async Task<Result<SalesReturnDetail>> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid returnId)
        => Result<SalesReturnDetail>.Success((await ReturnReader.FindAsync(s, actor.OrganizationId, branchId, returnId, withCosts: false))!);

    private static Result<SalesReturnDetail> Refuse(Error error) => Result<SalesReturnDetail>.Failure(error);
}
