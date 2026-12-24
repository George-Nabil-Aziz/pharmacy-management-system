using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>Positive amounts. <paramref name="Received"/> contains sales that were voided later, as the cash ledger does.</summary>
public sealed record MethodTotal(string Method, decimal Received, decimal Voided);

public sealed record TaxTotal(decimal RatePercent, decimal NetAmount, decimal TaxAmount);

/// <summary>
/// The sales of a cash session, for its report (US-06-10-AC5). Voided sales are counted only in <paramref name="VoidCount"/> and
/// <paramref name="VoidAmount"/>. The cash row of <paramref name="Payments"/> is equal to the cash sales and voids of the ledger, and
/// <paramref name="TotalAmount"/> to everything received minus everything voided.
/// </summary>
/// <param name="GrossAmount">Before discounts; with tax when the prices include it.</param>
public sealed record SalesFigures(
    int SaleCount, decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, decimal TaxAmount, decimal TotalAmount, int VoidCount, decimal VoidAmount,
    IReadOnlyList<TaxTotal> Taxes, IReadOnlyList<MethodTotal> Payments)
{
    internal static async Task<SalesFigures> OfAsync(DbSession s, Guid organizationId, Guid sessionId)
    {
        (string, object?)[] key = [("o", organizationId), ("id", sessionId)];
        var taxes = await s.QueryAsync("""
            SELECT l.tax_rate_percent, sum(l.net_amount), sum(l.tax_amount) FROM sales.sales s JOIN sales.sale_lines l ON l.sale_id = s.id
            WHERE s.organization_id = @o AND s.cash_session_id = @id AND s.status <> 'Voided' GROUP BY l.tax_rate_percent ORDER BY l.tax_rate_percent DESC
            """, r => new TaxTotal(r.GetDecimal(0), r.GetDecimal(1), r.GetDecimal(2)), key);
        var payments = await s.QueryAsync("""
            SELECT p.method, COALESCE(sum(p.amount) FILTER (WHERE p.amount > 0), 0), COALESCE(-sum(p.amount) FILTER (WHERE p.amount < 0), 0)
            FROM sales.sales s JOIN sales.payments p ON p.sale_id = s.id WHERE s.organization_id = @o AND s.cash_session_id = @id GROUP BY p.method ORDER BY p.method DESC
            """, r => new MethodTotal(r.GetString(0), r.GetDecimal(1), r.GetDecimal(2)), key);
        return (await s.FirstAsync("""
            SELECT count(*) FILTER (WHERE sold), COALESCE(sum(gross_amount) FILTER (WHERE sold), 0), COALESCE(sum(line_discount_total + invoice_discount_amount) FILTER (WHERE sold), 0),
                COALESCE(sum(net_amount) FILTER (WHERE sold), 0), COALESCE(sum(tax_amount) FILTER (WHERE sold), 0), COALESCE(sum(total_amount) FILTER (WHERE sold), 0),
                count(*) FILTER (WHERE NOT sold), COALESCE(sum(total_amount) FILTER (WHERE NOT sold), 0)
            FROM (SELECT *, status <> 'Voided' AS sold FROM sales.sales WHERE organization_id = @o AND cash_session_id = @id) s
            """, r => new SalesFigures((int)r.GetInt64(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), (int)r.GetInt64(6), r.GetDecimal(7), taxes, payments), key))!;
    }
}
