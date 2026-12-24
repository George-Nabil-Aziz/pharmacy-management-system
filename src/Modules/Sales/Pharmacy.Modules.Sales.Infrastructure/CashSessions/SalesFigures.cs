using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>Positive amounts. <paramref name="Received"/> contains sales that were voided later, as the cash ledger does.</summary>
/// <param name="Refunded">For returns that this session paid, also of sales of other sessions.</param>
public sealed record MethodTotal(string Method, decimal Received, decimal Voided, decimal Refunded);

/// <summary>Of the sales; the returned amounts are separate, not subtracted.</summary>
public sealed record TaxTotal(decimal RatePercent, decimal NetAmount, decimal TaxAmount, decimal ReturnedNetAmount, decimal ReturnedTaxAmount);

/// <summary>
/// The sales of a cash session, for its report (US-06-10-AC5). Voided sales are counted only in <paramref name="VoidCount"/> and
/// <paramref name="VoidAmount"/>. The cash row of <paramref name="Payments"/> is equal to the cash sales and voids of the ledger, and
/// <paramref name="TotalAmount"/> to everything received minus everything voided.
/// </summary>
/// <param name="GrossAmount">Before discounts; with tax when the prices include it.</param>
/// <param name="NetAmount">Without tax, before returns.</param>
/// <param name="ReturnNetAmount">Without tax. Returns belong to the session that paid the refund, whenever the sale was.</param>
/// <param name="NetSalesAmount"><paramref name="NetAmount"/> minus <paramref name="ReturnNetAmount"/>; negative when the session returned more than it sold.</param>
public sealed record SalesFigures(
    int SaleCount, decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, decimal TaxAmount, decimal TotalAmount, int VoidCount, decimal VoidAmount,
    int ReturnCount, decimal ReturnNetAmount, decimal ReturnTaxAmount, decimal ReturnTotalAmount, decimal NetSalesAmount, IReadOnlyList<TaxTotal> Taxes, IReadOnlyList<MethodTotal> Payments)
{
    internal static async Task<SalesFigures> OfAsync(DbSession s, Guid organizationId, Guid sessionId)
    {
        (string, object?)[] key = [("o", organizationId), ("id", sessionId)];
        var taxes = await s.QueryAsync("""
            SELECT rate, sum(net), sum(tax), sum(returned_net), sum(returned_tax) FROM (
                SELECT l.tax_rate_percent AS rate, l.net_amount AS net, l.tax_amount AS tax, 0 AS returned_net, 0 AS returned_tax FROM sales.sales s JOIN sales.sale_lines l ON l.sale_id = s.id
                WHERE s.organization_id = @o AND s.cash_session_id = @id AND s.status <> 'Voided'
                UNION ALL
                SELECT l.tax_rate_percent, 0, 0, n.refund_amount - n.tax_refund_amount, n.tax_refund_amount
                FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id
                WHERE t.organization_id = @o AND t.cash_session_id = @id) x
            GROUP BY rate ORDER BY rate DESC
            """, r => new TaxTotal(r.GetDecimal(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4)), key);
        var payments = await s.QueryAsync("""
            SELECT method, sum(greatest(paid, 0)), sum(greatest(-paid, 0)), sum(refunded) FROM (
                SELECT p.method, p.amount AS paid, 0 AS refunded FROM sales.sales s JOIN sales.payments p ON p.sale_id = s.id WHERE s.organization_id = @o AND s.cash_session_id = @id
                UNION ALL
                SELECT f.method, 0, f.amount FROM sales.refunds f WHERE f.organization_id = @o AND f.cash_session_id = @id) x
            GROUP BY method ORDER BY method DESC
            """, r => new MethodTotal(r.GetString(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3)), key);
        var returns = await s.ScalarAsync<long>("SELECT count(*) FROM sales.sales_returns WHERE organization_id = @o AND cash_session_id = @id", key);
        var (returnedNet, returnedTax) = (taxes.Sum(t => t.ReturnedNetAmount), taxes.Sum(t => t.ReturnedTaxAmount));
        return (await s.FirstAsync("""
            SELECT count(*) FILTER (WHERE sold), COALESCE(sum(gross_amount) FILTER (WHERE sold), 0), COALESCE(sum(line_discount_total + invoice_discount_amount) FILTER (WHERE sold), 0),
                COALESCE(sum(net_amount) FILTER (WHERE sold), 0), COALESCE(sum(tax_amount) FILTER (WHERE sold), 0), COALESCE(sum(total_amount) FILTER (WHERE sold), 0),
                count(*) FILTER (WHERE NOT sold), COALESCE(sum(total_amount) FILTER (WHERE NOT sold), 0)
            FROM (SELECT *, status <> 'Voided' AS sold FROM sales.sales WHERE organization_id = @o AND cash_session_id = @id) s
            """, r => new SalesFigures((int)r.GetInt64(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), (int)r.GetInt64(6), r.GetDecimal(7),
                (int)returns, returnedNet, returnedTax, returnedNet + returnedTax, r.GetDecimal(3) - returnedNet, taxes, payments), key))!;
    }
}
