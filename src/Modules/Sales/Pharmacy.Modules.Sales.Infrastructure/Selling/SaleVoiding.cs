using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="OverrideId">The approval of a manager, for a user who may not void sales.</param>
public sealed record VoidSaleInput(string? Reason, Guid? OverrideId);

/// <summary>
/// Cancels a sale of the same day completely: stock, payments and cash go back, the document and its number stay (US-06-20).
/// Lock order: idempotency record, sale, cash session, manager override, prescriptions and their items, batch balances,
/// number of the controlled register.
/// </summary>
public sealed class SaleVoiding(Db db, CashLedger cash, IManagerOverrides overrides, IInventoryLedger inventory, IPrescriptionDispensing dispensing)
{
    public async Task<Result<SaleDetail>> VoidAsync(Actor actor, Guid branchId, Guid saleId, VoidSaleInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (!actor.Can("sales.sales.void") && input.OverrideId is null)
        {
            return Refuse(SaleOverrideRequest.Void(saleId).AddTo(SalesErrors.VoidNotPermitted));
        }

        if (Text.Clean(input.Reason) is not { Length: >= 10 and <= 250 } reason)
        {
            return Refuse(Errors.Validation(("reason", "SALES.REASON_REQUIRED")));
        }

        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        return await db.TransactOnceAsync(request, s => VoidAsync(s, actor, context, saleId, reason, input.OverrideId), ct);
    }

    /// <summary>Runs again after a deadlock, so everything it does must be in the session.</summary>
    private async Task<Result<SaleDetail>> VoidAsync(DbSession s, Actor actor, StockContext context, Guid saleId, string reason, Guid? overrideId)
    {
        var branchId = context.BranchId;
        if (await LockedSale.FindAsync(s, actor, branchId, saleId) is not { } sale)
        {
            return Refuse(SalesErrors.SaleNotFound);
        }

        if (sale.Status == "Voided")
        {
            return Refuse(SalesErrors.NotVoidable("NotCompleted"));
        }

        // Also a return that waits for its approval. The lock of the sale keeps new ones out until the void is committed.
        (string, object?)[] key = [("o", actor.OrganizationId), ("id", saleId)];
        if (sale.Status != "Completed" || await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM sales.sales_returns WHERE organization_id = @o AND sale_id = @id AND status <> 'Rejected')", key))
        {
            return Refuse(SalesErrors.NotVoidable("HasReturns"));
        }

        if (sale.BusinessDate != context.BusinessDate)
        {
            return Refuse(SalesErrors.NotVoidable("OtherBusinessDate"));
        }

        // The money goes back into the drawer it came from, whoever voids the sale.
        var session = await CashLedger.LockOpenAsync(s, actor, branchId, sale.CashSessionId, ownOnly: false);
        if (!session.IsSuccess)
        {
            return Refuse(SalesErrors.NotVoidable("CashSessionClosed"));
        }

        Guid? approvedBy = null;
        if (!actor.Can("sales.sales.void"))
        {
            var approved = await SaleOverrideRequest.Void(saleId).ConsumeAsync(overrides, s, actor, branchId, overrideId!.Value, "Sale", saleId);
            if (!approved.IsSuccess)
            {
                return Refuse(approved.Error!);
            }

            approvedBy = approved.Value!.ApprovedByUserId;
        }

        var paidCash = await s.ScalarAsync<decimal>("SELECT COALESCE(sum(amount), 0) FROM sales.payments WHERE organization_id = @o AND sale_id = @id AND method = 'Cash'", key);
        if (paidCash > await CashLedger.ExpectedCashAsync(s, actor, session.Value!))
        {
            return Refuse(SalesErrors.NotEnoughCash);
        }

        await dispensing.LockSaleAsync(s.Transaction!, actor.OrganizationId, saleId, s.Ct);
        var taken = await s.QueryAsync("""
            SELECT a.batch_id, a.quantity_base_units, a.sale_line_id FROM sales.sale_line_allocations a JOIN sales.sale_lines l ON l.id = a.sale_line_id
            WHERE l.organization_id = @o AND l.sale_id = @id ORDER BY l.line_number, a.batch_id
            """, r => new BatchQuantity(r.GetGuid(0), r.GetInt32(1), r.GetGuid(2)), key);
        if (await inventory.ReturnAsync(s.Transaction!, context, StockReturn.SaleVoid, saleId, taken, s.Ct) is { } refused)
        {
            return Refuse(refused.ToError());
        }

        var controlled = await s.QueryAsync("SELECT DISTINCT medicine_id FROM sales.sale_lines WHERE organization_id = @o AND sale_id = @id AND is_controlled", r => r.GetGuid(0), key);
        await dispensing.ReverseAsync(s.Transaction!, context.For(actor), saleId, sale.InvoiceNumber, () => inventory.GetOnHandAsync(s.Transaction!, context, controlled, s.Ct), s.Ct);
        await s.ExecuteAsync("UPDATE sales.sales SET status = 'Voided', voided_at = @at, voided_by_user_id = @u, void_reason = @reason WHERE organization_id = @o AND id = @id",
            [.. key, ("at", context.At), ("u", actor.UserId), ("reason", reason)]);
        await s.ExecuteAsync("""
            INSERT INTO sales.payments (id, organization_id, sale_id, sequence, method, amount, reversal_of_payment_id, created_at, created_by)
            SELECT gen_random_uuid(), organization_id, sale_id, sequence + count(*) OVER (), method, -amount, id, @at, @u FROM sales.payments WHERE organization_id = @o AND sale_id = @id
            """, [.. key, ("at", context.At), ("u", actor.UserId)]);
        if (paidCash > 0)
        {
            await cash.AppendAsync(s, actor, session.Value!, new CashMovement(CashMovementType.SaleVoid, paidCash, "Sale", saleId, At: context.At));
        }

        await s.AuditAsync(actor, "SALES.SALE_VOIDED", "Sale", saleId, after: new { sale.InvoiceNumber, reason, approvedBy, sale.TotalAmount, sale.CashSessionId, cashierId = sale.CashierUserId }, branchId: branchId);
        return Result<SaleDetail>.Success((await SaleReader.FindAsync(s, actor.OrganizationId, branchId, saleId, withCosts: false))!);
    }

    private static Result<SaleDetail> Refuse(Error error) => Result<SaleDetail>.Failure(error);
}
