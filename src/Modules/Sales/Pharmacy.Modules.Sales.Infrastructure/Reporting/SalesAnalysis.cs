using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Sales.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Reporting;

/// <summary>Sums of stored amounts like <see cref="SalesReporting"/>, in other groups. The conditions are the same, so the totals are, too.</summary>
public sealed class SalesAnalysis(Db db, IUserDirectory users) : ISalesAnalysis
{
    private const string Sold = "s.organization_id = @o AND s.branch_id = @b AND s.business_date BETWEEN @from AND @to AND s.status <> 'Voided'";
    private const string Returned = "t.organization_id = @o AND t.branch_id = @b AND t.status = 'Completed' AND t.business_date BETWEEN @from AND @to";

    /// <summary>One entry for each line; the caller chooses the key and the name.</summary>
    private static string Entries(string saleKey, string returnKey, string saleName = "NULL::text", string returnName = "NULL::text", string join = "") => $"""
        SELECT {saleKey} AS key, {saleName} AS name, s.completed_at AS at, s.id AS sale_id, l.quantity_base_units AS quantity, l.net_amount + l.discount_amount_ex_tax AS gross, l.discount_amount_ex_tax AS discount, 0.00 AS returned
        FROM sales.sales s JOIN sales.sale_lines l ON l.sale_id = s.id {join} WHERE {Sold}
        UNION ALL
        SELECT {returnKey}, {returnName}, t.completed_at, NULL, 0, 0.00, 0.00, n.refund_amount - n.tax_refund_amount
        FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id JOIN sales.cash_sessions c ON c.id = t.cash_session_id {join} WHERE {Returned}
        """;

    private async Task<IReadOnlyList<SalesGroup<TKey>>> GroupAsync<TKey>(string entries, (string, object?)[] parameters, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync($"""
            SELECT key, (array_agg(name ORDER BY at DESC))[1], sum(quantity)::bigint, count(DISTINCT sale_id)::integer, sum(gross), sum(discount), sum(returned) FROM ({entries}) e GROUP BY key ORDER BY key
            """, r => new SalesGroup<TKey>(r.GetFieldValue<TKey>(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt64(2), r.GetInt32(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6)), parameters);
    }

    public Task<IReadOnlyList<SalesGroup<Guid>>> GetByCashierAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        => GroupAsync<Guid>(Entries("s.cashier_user_id", "c.user_id", "s.cashier_name", "c.user_name"), Scope(organizationId, branchId, from, to), cancellationToken);

    public Task<IReadOnlyList<SalesGroup<Guid>>> GetByMedicineAsync(
        Guid organizationId, Guid branchId, DateOnly from, DateOnly to, IReadOnlyDictionary<Guid, Guid>? groups, CancellationToken cancellationToken)
        => groups is null
            ? GroupAsync<Guid>(Entries("l.medicine_id", "l.medicine_id"), Scope(organizationId, branchId, from, to), cancellationToken)
            : GroupAsync<Guid>(Entries("g.id", "g.id", join: "JOIN unnest(@medicines, @groups) AS g (medicine_id, id) ON g.medicine_id = l.medicine_id"),
                [.. Scope(organizationId, branchId, from, to), ("medicines", groups.Keys.ToArray()), ("groups", groups.Values.ToArray())], cancellationToken);

    public Task<IReadOnlyList<SalesGroup<int>>> GetByHourAsync(Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        => GroupAsync<int>(Entries("EXTRACT(hour FROM s.completed_at AT TIME ZONE @tz)::integer", "EXTRACT(hour FROM t.completed_at AT TIME ZONE @tz)::integer"), [.. Scope(organizationId, branchId, from, to), ("tz", timeZone)], cancellationToken);

    private sealed record ReturnRow(
        Guid Id, string Number, DateOnly BusinessDate, Guid SaleId, string InvoiceNumber, DateOnly SaleBusinessDate, string Reason, string CompletedByName, Guid? ApprovedBy, decimal Cash, decimal Card, ReturnedItem Item);

    public async Task<IReadOnlyList<CompletedReturn>> GetReturnsAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        List<ReturnRow> rows;
        await using (var s = await db.OpenAsync(cancellationToken))
        {
            rows = await s.QueryAsync($"""
                SELECT t.id, t.return_number, t.business_date, s.id, s.invoice_number, s.business_date, t.reason, c.user_name, t.approved_by, f.cash, f.card,
                    l.medicine_id, a.batch_number, n.quantity_base_units, n.refund_amount - n.tax_refund_amount, n.tax_refund_amount, n.disposition
                FROM sales.sales_returns t JOIN sales.sales s ON s.id = t.sale_id JOIN sales.cash_sessions c ON c.id = t.cash_session_id JOIN sales.sales_return_lines n ON n.sales_return_id = t.id
                    JOIN sales.sale_lines l ON l.id = n.sale_line_id JOIN sales.sale_line_allocations a ON a.id = n.sale_line_allocation_id
                    CROSS JOIN LATERAL (SELECT COALESCE(sum(amount) FILTER (WHERE method = 'Cash'), 0.00) AS cash, COALESCE(sum(amount) FILTER (WHERE method = 'Card'), 0.00) AS card FROM sales.refunds WHERE sales_return_id = t.id) f
                WHERE {Returned} ORDER BY t.completed_at, t.id, n.line_number
                """, r => new ReturnRow(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetGuid(3), r.GetString(4), r.GetFieldValue<DateOnly>(5), r.GetString(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetGuid(8),
                    r.GetDecimal(9), r.GetDecimal(10), new ReturnedItem(r.GetGuid(11), r.GetString(12), r.GetInt32(13), r.GetDecimal(14), r.GetDecimal(15), r.GetString(16))), Scope(organizationId, branchId, from, to));
        }

        var names = rows.Exists(r => r.ApprovedBy is not null) ? (await users.ListAsync(organizationId, null, cancellationToken)).ToDictionary(u => u.Id, u => u.FullName) : [];
        return [.. rows.GroupBy(r => r.Id).Select(g => (First: g.First(), Items: g.Select(r => r.Item).ToList())).Select(r => new CompletedReturn(
            r.First.Id, r.First.Number, r.First.BusinessDate, r.First.SaleId, r.First.InvoiceNumber, r.First.SaleBusinessDate, r.First.Reason, r.First.CompletedByName,
            r.First.ApprovedBy is { } approver ? names.GetValueOrDefault(approver, "") : null, r.Items, [new(PaymentRules.Cash, 0.00m, r.First.Cash), new(PaymentRules.Card, 0.00m, r.First.Card)]))];
    }

    public async Task<IReadOnlyList<SalesTax>> GetTaxesAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT code, rate, sum(net), sum(tax), sum(returned_net), sum(returned_tax) FROM (
                SELECT l.tax_category_code AS code, l.tax_rate_percent AS rate, l.net_amount AS net, l.tax_amount AS tax, 0.00 AS returned_net, 0.00 AS returned_tax FROM sales.sales s JOIN sales.sale_lines l ON l.sale_id = s.id WHERE {Sold}
                UNION ALL
                SELECT l.tax_category_code, l.tax_rate_percent, 0.00, 0.00, n.refund_amount - n.tax_refund_amount, n.tax_refund_amount
                FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id WHERE {Returned}) x
            GROUP BY code, rate ORDER BY rate DESC, code
            """, r => new SalesTax(r.GetString(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5)), Scope(organizationId, branchId, from, to));
    }

    public async Task<IReadOnlyList<DiscardedItem>> GetDiscardedAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT n.disposition_business_date, l.medicine_id, n.batch_id, a.batch_number, n.quantity_base_units, n.unit_cost, n.cost_amount, t.id, t.return_number
            FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id JOIN sales.sale_line_allocations a ON a.id = n.sale_line_allocation_id
            WHERE t.organization_id = @o AND t.branch_id = @b AND t.status = 'Completed' AND n.disposition = 'Discarded' AND n.disposition_business_date BETWEEN @from AND @to ORDER BY n.disposition_at, n.id
            """, r => new DiscardedItem(r.GetFieldValue<DateOnly>(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetInt32(4), r.GetDecimal(5), r.GetDecimal(6), r.GetGuid(7), r.GetString(8)), Scope(organizationId, branchId, from, to));
    }

    public async Task<OpenCash> GetOpenCashAsync(Guid organizationId, Guid branchId, Guid exceptUserId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.FirstAsync("""
            SELECT count(DISTINCT c.id) FILTER (WHERE c.user_id <> @u)::integer, COALESCE(sum(m.amount) FILTER (WHERE c.user_id <> @u), 0.00), COALESCE(bool_or(c.user_id = @u), false) FROM sales.cash_sessions c JOIN sales.cash_movements m ON m.organization_id = c.organization_id AND m.cash_session_id = c.id
            WHERE c.organization_id = @o AND c.branch_id = @b AND c.status = 'Open'
            """, r => new OpenCash(r.GetInt32(0), r.GetDecimal(1), r.GetBoolean(2)), ("o", organizationId), ("b", branchId), ("u", exceptUserId)))!;
    }

    public async Task<IReadOnlyDictionary<Guid, DateOnly>> GetLastSaleDatesAsync(Guid organizationId, Guid branchId, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(medicineIds);
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("""
            SELECT l.medicine_id, max(s.business_date) FROM sales.sale_lines l JOIN sales.sales s ON s.id = l.sale_id
            WHERE l.organization_id = @o AND l.medicine_id = ANY(@medicines) AND s.branch_id = @b AND s.status <> 'Voided' GROUP BY l.medicine_id
            """, r => (Id: r.GetGuid(0), Date: r.GetFieldValue<DateOnly>(1)), ("o", organizationId), ("b", branchId), ("medicines", medicineIds.ToArray()))).ToDictionary(x => x.Id, x => x.Date);
    }

    public async Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, string timeZone, DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        // A sale is voided only on its own date, so no older sale can have changed; that lets the index on the date do the work.
        return await s.QueryAsync("""
            SELECT business_date FROM sales.sales WHERE organization_id = @o AND branch_id = @b AND business_date >= (@since AT TIME ZONE @tz)::date AND (completed_at >= @since OR voided_at >= @since)
            UNION SELECT business_date FROM sales.sales_returns WHERE organization_id = @o AND branch_id = @b AND status = 'Completed' AND completed_at >= @since
            UNION SELECT n.disposition_business_date FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id WHERE t.organization_id = @o AND t.branch_id = @b AND n.disposition_at >= @since
            UNION SELECT (closed_at AT TIME ZONE @tz)::date FROM sales.cash_sessions WHERE organization_id = @o AND branch_id = @b AND closed_at >= @since
            """, r => r.GetFieldValue<DateOnly>(0), ("o", organizationId), ("b", branchId), ("tz", timeZone), ("since", since.UtcDateTime));
    }

    private static (string, object?)[] Scope(Guid organizationId, Guid branchId, DateOnly from, DateOnly to) => [("o", organizationId), ("b", branchId), ("from", from), ("to", to)];
}
