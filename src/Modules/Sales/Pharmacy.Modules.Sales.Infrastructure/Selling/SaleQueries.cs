using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="InvoiceNumber">The number or its end, for example <c>000123</c>.</param>
/// <param name="From">First business date.</param>
/// <param name="To">Last business date; today when only <paramref name="From"/> is given.</param>
/// <param name="Sort"><c>completedAt</c>, <c>totalAmount</c> or <c>invoiceNumber</c>, with <c>-</c> for descending. Newest first when it is missing.</param>
public sealed record SaleFilter(
    string? InvoiceNumber, DateOnly? From, DateOnly? To, Guid? CashierUserId, Guid? MedicineId, string? PaymentMethod, string? Status, decimal? MinTotal, decimal? MaxTotal, string? Sort, Guid? PatientId);

public sealed record SaleSummary(
    Guid Id, string InvoiceNumber, string Status, DateOnly BusinessDate, DateTimeOffset CompletedAt, Guid CashierUserId, string CashierName, decimal TotalAmount, IReadOnlyList<string> PaymentMethods);

/// <summary>Completed sales of a branch (US-06-18, US-06-19).</summary>
public sealed class SaleQueries(Db db, TimeProvider clock, IPatientDirectory patients)
{
    private const int MaxDays = 366;
    private static readonly Error CostsDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to see costs.", ErrorKind.Forbidden);

    public async Task<Result<Page<SaleSummary>>> SearchAsync(Actor actor, Guid branchId, SaleFilter filter, Paging paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(paging);
        var to = filter.To ?? new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        var order = filter.Sort switch
        {
            null or "-completedAt" => "completed_at DESC",
            "completedAt" => "completed_at",
            "totalAmount" => "total_amount",
            "-totalAmount" => "total_amount DESC",
            "invoiceNumber" => "invoice_number",
            "-invoiceNumber" => "invoice_number DESC",
            _ => null,
        };
        var errors = new List<(string, string)>();
        if (filter.From is { } from && (from > to || to.DayNumber - from.DayNumber >= MaxDays)) errors.Add(("from", "COMMON.DATE_RANGE_INVALID"));
        if (filter.Status is not (null or "Completed" or "PartiallyReturned" or "Returned" or "Voided")) errors.Add(("status", "COMMON.VALUE_INVALID"));
        if (filter.PaymentMethod is not (null or PaymentRules.Cash or PaymentRules.Card)) errors.Add(("paymentMethod", "COMMON.VALUE_INVALID"));
        if (filter.MinTotal > filter.MaxTotal) errors.Add(("minTotal", "COMMON.OUT_OF_RANGE"));
        if (order is null) errors.Add(("sort", "COMMON.VALUE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<Page<SaleSummary>>.Failure(Errors.Validation([.. errors]));
        }

        // All records of the person, because a merge changes no sale (US-07-15).
        var ofPatient = filter.PatientId is { } patientId ? (await patients.RecordsOfAsync(actor.OrganizationId, patientId, null, ct)).ToArray() : null;
        const string where = """
            WHERE s.organization_id = @o AND s.branch_id = @b AND (@number::text IS NULL OR right(s.invoice_number, length(@number)) = upper(@number))
              AND (@from::date IS NULL OR s.business_date >= @from) AND (@to::date IS NULL OR s.business_date <= @to)
              AND (@cashier::uuid IS NULL OR s.cashier_user_id = @cashier) AND (@status::text IS NULL OR s.status = @status)
              AND (@min::numeric IS NULL OR s.total_amount >= @min) AND (@max::numeric IS NULL OR s.total_amount <= @max)
              AND (@method::text IS NULL OR EXISTS (SELECT 1 FROM sales.payments p WHERE p.sale_id = s.id AND p.method = @method))
              AND (@medicine::uuid IS NULL OR EXISTS (SELECT 1 FROM sales.sale_lines l WHERE l.sale_id = s.id AND l.medicine_id = @medicine))
              AND (@patients::uuid[] IS NULL OR s.patient_id = ANY(@patients))
            """;
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("number", Text.Clean(filter.InvoiceNumber)), ("from", filter.From), ("to", filter.To), ("cashier", filter.CashierUserId), ("status", filter.Status),
            ("min", filter.MinTotal), ("max", filter.MaxTotal), ("method", filter.PaymentMethod), ("medicine", filter.MedicineId), ("patients", ofPatient),
        ];
        await using var s = await db.OpenAsync(ct);
        // On Windows the start of parallel workers takes longer than the search itself (PERFORMANCE-RESULTS §4). The pool resets it with the connection.
        await s.ExecuteAsync("SET max_parallel_workers_per_gather = 0");
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM sales.sales s " + where, parameters);
        // The page first and its payments afterwards: otherwise the payments of all sales on the pages before it are read too.
        var items = await s.QueryAsync($"""
            SELECT s.*, ARRAY(SELECT DISTINCT p.method::text FROM sales.payments p WHERE p.sale_id = s.id ORDER BY 1)
            FROM (SELECT s.id, s.invoice_number, s.status, s.business_date, s.completed_at, s.cashier_user_id, s.cashier_name, s.total_amount
                FROM sales.sales s {where} ORDER BY s.{order}, s.id LIMIT @limit OFFSET @offset) s
            ORDER BY s.{order}, s.id
            """, r => new SaleSummary(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetFieldValue<DateTimeOffset>(4), r.GetGuid(5), r.GetString(6), r.GetDecimal(7), r.GetFieldValue<string[]>(8)),
            [.. parameters, ("limit", paging.Size), ("offset", paging.Offset)]);
        return Result<Page<SaleSummary>>.Success(new Page<SaleSummary>(items, paging.Number, paging.Size, total));
    }

    /// <param name="include"><c>costs</c> asks for the costs explicitly and is refused without the permission; otherwise they are just left out.</param>
    public async Task<Result<SaleDetail>> GetAsync(Actor actor, Guid branchId, Guid saleId, string? include, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var withCosts = actor.Can("sales.sales.read-cost");
        if (include == "costs" && !withCosts)
        {
            return Result<SaleDetail>.Failure(CostsDenied);
        }

        await using var s = await db.OpenAsync(ct);
        var sale = await SaleReader.FindAsync(s, actor.OrganizationId, branchId, saleId, withCosts);
        return sale is null ? Result<SaleDetail>.Failure(SalesErrors.SaleNotFound) : Result<SaleDetail>.Success(sale);
    }
}
