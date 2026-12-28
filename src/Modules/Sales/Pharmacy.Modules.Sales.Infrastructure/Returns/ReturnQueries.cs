using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <param name="Status"><c>PendingApproval</c> gives what a manager has to decide.</param>
/// <param name="From">First business date.</param>
/// <param name="To">Last business date.</param>
public sealed record ReturnFilter(string? Status, Guid? SaleId, DateOnly? From, DateOnly? To);

public sealed record SalesReturnSummary(
    Guid Id, string? ReturnNumber, string Status, Guid SaleId, string InvoiceNumber, DateOnly BusinessDate, DateTimeOffset CreatedAt, Guid CreatedByUserId, string CreatedByName, bool OutOfWindow, decimal RefundTotal);

/// <summary>A returned item that waits for its inspection (US-06-24-AC1).</summary>
/// <param name="ReturnDate">Business date of the return; <paramref name="AgeDays"/> counts from it.</param>
/// <param name="IsOverdue">Waiting for more than 7 days.</param>
public sealed record InspectionItem(
    Guid ReturnId, Guid LineId, string ReturnNumber, DateOnly ReturnDate, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, bool IsControlled, string BaseUnitNameEn, string? BaseUnitNameAr,
    string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, int AgeDays, bool IsOverdue);

/// <summary>Returns of a branch and its inspection queue.</summary>
public sealed class ReturnQueries(Db db, CashLedger cash)
{
    private const int MaxDays = 366;
    private const int OverdueAfterDays = 7;

    public async Task<Result<Page<SalesReturnSummary>>> SearchAsync(Actor actor, Guid branchId, ReturnFilter filter, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(paging);
        var to = filter.To ?? cash.BusinessDateNow(actor, branchId);
        var errors = new List<(string, string)>();
        if (filter.From is { } from && (from > to || to.DayNumber - from.DayNumber >= MaxDays)) errors.Add(("from", "COMMON.DATE_RANGE_INVALID"));
        if (filter.Status is not (null or "PendingApproval" or "Completed" or "Rejected")) errors.Add(("status", "COMMON.VALUE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<Page<SalesReturnSummary>>.Failure(Errors.Validation([.. errors]));
        }

        const string where = """
            WHERE t.organization_id = @o AND t.branch_id = @b AND (@status::text IS NULL OR t.status = @status) AND (@sale::uuid IS NULL OR t.sale_id = @sale)
              AND (@from::date IS NULL OR t.business_date >= @from) AND (@to::date IS NULL OR t.business_date <= @to)
            """;
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("status", filter.Status), ("sale", filter.SaleId), ("from", filter.From), ("to", filter.To)];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM sales.sales_returns t " + where, parameters);
        var items = await s.QueryAsync($"""
            SELECT t.id, t.return_number, t.status, t.sale_id, s.invoice_number, t.business_date, t.created_at, t.created_by, t.created_by_name, t.out_of_window, t.refund_total
            FROM sales.sales_returns t JOIN sales.sales s ON s.id = t.sale_id {where} ORDER BY t.created_at DESC, t.id LIMIT @limit OFFSET @offset
            """, r => new SalesReturnSummary(r.GetGuid(0), r.Get<string>("return_number"), r.GetString(2), r.GetGuid(3), r.GetString(4), r.GetFieldValue<DateOnly>(5), r.GetFieldValue<DateTimeOffset>(6), r.GetGuid(7),
                r.GetString(8), r.GetBoolean(9), r.GetDecimal(10)),
            [.. parameters, ("limit", paging.Size), ("offset", paging.Offset)]);
        return Result<Page<SalesReturnSummary>>.Success(new Page<SalesReturnSummary>(items, paging.Number, paging.Size, total));
    }

    public async Task<Result<SalesReturnDetail>> GetAsync(Actor actor, Guid branchId, Guid returnId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var found = await ReturnReader.FindAsync(s, actor.OrganizationId, branchId, returnId, actor.Can("sales.sales.read-cost"));
        if (found?.Status == "PendingApproval")
        {
            var (payments, refunded) = await ReturnableSale.PaymentsAsync(s, actor.OrganizationId, found.SaleId);
            found = found with
            {
                SuggestedRefunds = ReturnRules.Suggest(found.RefundTotal, payments, refunded),
                RefundableCards = ReturnRules.CardsLeft(payments, refunded),
                OtherReturnsTotal = await s.ScalarAsync<decimal>("SELECT COALESCE(sum(refund_total), 0) FROM sales.sales_returns WHERE organization_id = @o AND sale_id = @sale AND id <> @id AND status <> 'Rejected'",
                    ("o", actor.OrganizationId), ("sale", found.SaleId), ("id", returnId)),
            };
        }

        return found is null ? Result<SalesReturnDetail>.Failure(SalesErrors.ReturnNotFound) : Result<SalesReturnDetail>.Success(found);
    }

    /// <summary>The oldest first.</summary>
    public async Task<Page<InspectionItem>> InspectionQueueAsync(Actor actor, Guid branchId, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(paging);
        const string from = """
            FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id
            WHERE t.organization_id = @o AND t.branch_id = @b AND t.status = 'Completed' AND n.disposition = 'PendingInspection'
            """;
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId)];
        var today = cash.BusinessDateNow(actor, branchId);
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) " + from, parameters);
        var items = await s.QueryAsync($"""
            SELECT q.*, l.medicine_id, l.medicine_name_en, l.medicine_name_ar, l.is_controlled, l.base_unit_name_en, l.base_unit_name_ar, a.batch_number, a.expiry_date
            FROM (SELECT t.id AS return_id, n.id AS line_id, t.return_number, t.business_date, t.completed_at, n.line_number, n.quantity_base_units, n.sale_line_id, n.sale_line_allocation_id {from}
                  ORDER BY t.completed_at, t.id, n.line_number LIMIT @limit OFFSET @offset) q
            JOIN sales.sale_lines l ON l.id = q.sale_line_id JOIN sales.sale_line_allocations a ON a.id = q.sale_line_allocation_id ORDER BY q.completed_at, q.return_id, q.line_number
            """, r =>
            {
                var date = r.Get<DateOnly>("business_date");
                var age = today.DayNumber - date.DayNumber;
                return new InspectionItem(
                    r.Get<Guid>("return_id"), r.Get<Guid>("line_id"), r.Get<string>("return_number")!, date, r.Get<Guid>("medicine_id"), r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"),
                    r.Get<bool>("is_controlled"), r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"),
                    r.Get<int>("quantity_base_units"), age, age > OverdueAfterDays);
            }, [.. parameters, ("limit", paging.Size), ("offset", paging.Offset)]);
        return new Page<InspectionItem>(items, paging.Number, paging.Size, total);
    }
}
