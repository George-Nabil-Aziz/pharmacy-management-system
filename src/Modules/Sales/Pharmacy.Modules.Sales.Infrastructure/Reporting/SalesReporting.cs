using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Reporting;

/// <summary>
/// Sums of the amounts stored on sales, never calculated again from prices or costs (BR-09-002). Each method is one SQL
/// statement, so its figures belong to the same moment also while others sell.
/// </summary>
public sealed class SalesReporting(Db db) : ISalesReporting
{
    private const string InScope = "s.organization_id = @o AND s.branch_id = @b AND s.business_date BETWEEN @from AND @to";

    // Entries of the report: (business_date, medicine_id, gross, discount, returned, tax, tax_reversed, cost, restocked).
    // A return counts on the date of its completion, the cost of its goods on the date they were restocked; both can be later than the sale (BR-09-005).
    // Gross without tax is net plus discount without tax, so gross - discount = net exactly, also when prices include tax.
    private const string Lines = $"""
        SELECT s.business_date, l.medicine_id, l.net_amount + l.discount_amount_ex_tax AS gross, l.discount_amount_ex_tax AS discount, 0.00 AS returned,
            l.tax_amount AS tax, 0.00 AS tax_reversed, 0.00 AS cost, 0.00 AS restocked
        FROM sales.sales s JOIN sales.sale_lines l ON l.sale_id = s.id WHERE {InScope} AND s.status <> 'Voided'
        """;
    private const string Costs = $"""
        SELECT s.business_date, l.medicine_id, 0.00, 0.00, 0.00, 0.00, 0.00, a.cost_amount, 0.00
        FROM sales.sales s JOIN sales.sale_lines l ON l.sale_id = s.id JOIN sales.sale_line_allocations a ON a.sale_line_id = l.id WHERE {InScope} AND s.status <> 'Voided'
        """;

    private const string Completed = "t.organization_id = @o AND t.branch_id = @b AND t.status = 'Completed'";
    private const string Returned = $"""
        SELECT t.business_date, l.medicine_id, 0.00, 0.00, n.refund_amount - n.tax_refund_amount, 0.00, n.tax_refund_amount, 0.00, 0.00
        FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id
        WHERE {Completed} AND t.business_date BETWEEN @from AND @to
        """;
    private const string Restocked = $"""
        SELECT n.disposition_business_date, l.medicine_id, 0.00, 0.00, 0.00, 0.00, 0.00, 0.00, n.cost_amount
        FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id
        WHERE {Completed} AND n.disposition = 'Restocked' AND n.disposition_business_date BETWEEN @from AND @to
        """;

    public async Task<IReadOnlyList<SalesDay>> GetDaysAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        // A sale can be voided only on its own business date (BR-06-017), so that is also the date of the void.
        // FULL JOIN: a date can have returns and no sale.
        return await s.QueryAsync($"""
            WITH documents AS (
                SELECT s.business_date, count(*) FILTER (WHERE s.status <> 'Voided') AS sales, count(*) FILTER (WHERE s.status = 'Voided') AS voids,
                    COALESCE(sum(s.total_amount) FILTER (WHERE s.status = 'Voided'), 0.00) AS voided
                FROM sales.sales s WHERE {InScope} GROUP BY s.business_date),
            amounts AS (
                SELECT business_date, sum(gross) AS gross, sum(discount) AS discount, sum(returned) AS returned, sum(tax) AS tax, sum(tax_reversed) AS tax_reversed
                FROM ({Lines} UNION ALL {Returned}) entries GROUP BY business_date),
            paid AS (
                SELECT s.business_date, COALESCE(sum(p.amount) FILTER (WHERE p.method = 'Cash'), 0.00) AS cash, COALESCE(sum(p.amount) FILTER (WHERE p.method = 'Card'), 0.00) AS card
                FROM sales.sales s JOIN sales.payments p ON p.sale_id = s.id WHERE {InScope} AND s.status <> 'Voided' GROUP BY s.business_date),
            refunded AS (
                SELECT t.business_date, COALESCE(sum(f.amount) FILTER (WHERE f.method = 'Cash'), 0.00) AS cash_back, COALESCE(sum(f.amount) FILTER (WHERE f.method = 'Card'), 0.00) AS card_back
                FROM sales.sales_returns t JOIN sales.refunds f ON f.sales_return_id = t.id WHERE {Completed} AND t.business_date BETWEEN @from AND @to GROUP BY t.business_date),
            taken_back AS (
                SELECT t.business_date, count(*) AS returns FROM sales.sales_returns t WHERE {Completed} AND t.business_date BETWEEN @from AND @to GROUP BY t.business_date)
            SELECT business_date, COALESCE(sales, 0), COALESCE(gross, 0.00), COALESCE(discount, 0.00), COALESCE(returned, 0.00), COALESCE(tax, 0.00), COALESCE(tax_reversed, 0.00),
                COALESCE(voids, 0), COALESCE(voided, 0.00), COALESCE(cash, 0.00), COALESCE(card, 0.00), COALESCE(cash_back, 0.00), COALESCE(card_back, 0.00), COALESCE(returns, 0)
            FROM documents FULL JOIN amounts USING (business_date) FULL JOIN paid USING (business_date) FULL JOIN refunded USING (business_date) FULL JOIN taken_back USING (business_date) ORDER BY business_date
            """,
            r => new SalesDay(r.GetFieldValue<DateOnly>(0), (int)r.GetInt64(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6), (int)r.GetInt64(7), r.GetDecimal(8),
                [new MethodAmounts(PaymentRules.Cash, r.GetDecimal(9), r.GetDecimal(11)), new MethodAmounts(PaymentRules.Card, r.GetDecimal(10), r.GetDecimal(12))], (int)r.GetInt64(13)),
            Scope(organizationId, branchId, from, to));
    }

    public Task<IReadOnlyDictionary<DateOnly, SalesAmounts>> GetAmountsByDayAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        => GetAmountsAsync<DateOnly>("business_date", Scope(organizationId, branchId, from, to), cancellationToken);

    public Task<IReadOnlyDictionary<Guid, SalesAmounts>> GetAmountsByMedicineAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        => GetAmountsAsync<Guid>("medicine_id", Scope(organizationId, branchId, from, to), cancellationToken);

    public async Task<IReadOnlyList<ClosedCashSession>> GetClosedCashSessionsAsync(
        Guid organizationId, Guid branchId, string timeZone, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT id, (closed_at AT TIME ZONE @tz)::date, user_id, user_name, opened_at, closed_at, closed_by_name, closing_type, expected_cash, counted_cash, variance, variance_note,
                (SELECT count(*)::integer FROM sales.refused_cash_counts r WHERE r.organization_id = cash_sessions.organization_id AND r.cash_session_id = cash_sessions.id) AS refused_counts
            FROM sales.cash_sessions
            WHERE organization_id = @o AND branch_id = @b AND status = 'Closed' AND (closed_at AT TIME ZONE @tz)::date BETWEEN @from AND @to ORDER BY closed_at, id
            """, r => new ClosedCashSession(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetGuid(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.GetFieldValue<DateTimeOffset>(5), r.GetString(6),
                r.GetString(7), r.GetDecimal(8), r.GetDecimal(9), r.GetDecimal(10), r.Get<string>("variance_note"), r.Get<int>("refused_counts")), [.. Scope(organizationId, branchId, from, to), ("tz", timeZone)]);
    }

    /// <param name="key">A column of the entries.</param>
    private async Task<IReadOnlyDictionary<TKey, SalesAmounts>> GetAmountsAsync<TKey>(string key, (string, object?)[] scope, CancellationToken ct)
        where TKey : notnull
    {
        await using var s = await db.OpenAsync(ct);
        return (await s.QueryAsync($"SELECT {key}, sum(gross), sum(discount), sum(returned), sum(cost), sum(restocked) FROM ({Lines} UNION ALL {Costs} UNION ALL {Returned} UNION ALL {Restocked}) entries GROUP BY {key}",
            r => (Key: r.GetFieldValue<TKey>(0), Amounts: new SalesAmounts(r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5))), scope)).ToDictionary(e => e.Key, e => e.Amounts);
    }

    private static (string, object?)[] Scope(Guid organizationId, Guid branchId, DateOnly from, DateOnly to) => [("o", organizationId), ("b", branchId), ("from", from), ("to", to)];
}
