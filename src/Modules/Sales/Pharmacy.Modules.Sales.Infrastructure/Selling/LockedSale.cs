using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>
/// A sale whose row is locked until the transaction ends. Whatever changes a completed sale (void, return, approval,
/// disposition) locks it first, right after the idempotency record, so these operations run one after the other. A new sale never
/// locks an existing one, so taking the cash session after it cannot deadlock with a sale in progress.
/// </summary>
internal sealed record LockedSale(Guid Id, string InvoiceNumber, string Status, DateOnly BusinessDate, Guid CashSessionId, decimal TotalAmount, Guid CashierUserId)
{
    /// <summary>Null when the branch has no such sale.</summary>
    public static Task<LockedSale?> FindAsync(DbSession s, Actor actor, Guid branchId, Guid saleId)
        => s.FirstAsync("SELECT id, invoice_number, status, business_date, cash_session_id, total_amount, cashier_user_id FROM sales.sales WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE",
            r => new LockedSale(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetGuid(4), r.GetDecimal(5), r.GetGuid(6)), ("o", actor.OrganizationId), ("b", branchId), ("id", saleId));
}
