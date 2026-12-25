// SAC-09-02: the figures of the reports against the same figures computed independently from the documents and the stock ledger.
/** Rules RC-01, RC-02, RC-03, RC-05, RC-06 and RC-09 over the period, each day and in total. The difference must be 0.00. */
export async function reportFigures(db, accountant, url, from, to) {
  const get = async (address) => (await accountant.get(`${url}/reports/${address}`)).json;
  const all = async (address) => {
    const first = await get(`${address}&pageSize=100&page=1`);
    const items = [...first.items];
    for (let page = 2; items.length < first.totalCount; page++) items.push(...(await get(`${address}&pageSize=100&page=${page}`)).items);
    return { items, totals: first.totals };
  };
  const period = `from=${from}&to=${to}`;
  const [daily, profit, byCategory, cash] = [await all(`sales/daily?${period}`), await all(`profit?${period}`), await all(`profit?${period}&groupBy=category`), await all(`cash-reconciliation?${period}`)];
  const cents = (v) => Math.round(Number(v ?? 0) * 100);
  const scope = [from, to];
  // The money of a day comes from the payments and refunds, the cost of goods from the stock ledger: neither is what the reports read.
  const { rows } = await db.query(`
    SELECT d.day::text, COALESCE(p.paid, 0) AS paid, COALESCE(f.refunded, 0) AS refunded, COALESCE(c.cogs, 0) AS cogs, COALESCE(s.sales, 0) AS sales FROM (SELECT $1::date + i AS day FROM generate_series(0, $2::date - $1::date) i) d
    LEFT JOIN (SELECT s.business_date AS day, sum(p.amount) AS paid FROM sales.payments p JOIN sales.sales s ON s.id = p.sale_id GROUP BY 1) p USING (day)
    LEFT JOIN (SELECT t.business_date AS day, sum(f.amount) AS refunded FROM sales.refunds f JOIN sales.sales_returns t ON t.id = f.sales_return_id GROUP BY 1) f USING (day)
    LEFT JOIN (SELECT business_date AS day, -sum(sign(quantity_delta::numeric) * round(abs(quantity_delta) * unit_cost, 2)) AS cogs FROM inventory.stock_movements WHERE type IN ('Sale', 'SaleVoid', 'SalesReturn') GROUP BY 1) c USING (day)
    LEFT JOIN (SELECT business_date AS day, count(*) FILTER (WHERE status <> 'Voided') AS sales FROM sales.sales GROUP BY 1) s USING (day)`, scope);
  const facts = new Map(rows.map((r) => [r.day, r]));
  const problems = [];
  const rule = (name, difference, where = 'total') => { if (difference !== 0) problems.push(`${name} differs by ${(difference / 100).toFixed(2)} (${where})`); };
  const payments = (row, what) => row.payments.reduce((sum, p) => sum + cents(p[what]), 0);
  let checked = 0;
  for (const row of daily.items) {
    const fact = facts.get(row.businessDate);
    rule('RC-01 received', payments(row, 'received') - cents(fact.paid), row.businessDate);
    rule('RC-02 refunded', payments(row, 'refunded') - cents(fact.refunded), row.businessDate);
    rule('RC-03 net sales + tax = cash flow', cents(row.netSales) + cents(row.netTaxCollected) - payments(row, 'received') + payments(row, 'refunded'), row.businessDate);
    rule('number of sales', (row.saleCount - Number(fact.sales)) * 100, row.businessDate);
    checked += 4;
  }
  for (const row of profit.items) { rule('RC-05 cost of goods sold = stock ledger', cents(row.cogs) - cents(facts.get(row.businessDate).cogs), row.businessDate); checked++; }
  const sum = (items, field) => items.reduce((s, i) => s + cents(i[field]), 0);
  for (const field of ['grossSales', 'discounts', 'salesReturns', 'netSales', 'netTaxCollected']) rule(`RC-09 ${field}`, sum(daily.items, field) - cents(daily.totals[field]));
  for (const field of ['netSales', 'cogs', 'grossProfit']) {
    rule(`RC-09 ${field} by day`, sum(profit.items, field) - cents(profit.totals[field]));
    rule(`RC-09 ${field} by category`, sum(byCategory.items, field) - cents(profit.totals[field]));
  }
  rule('net sales of both reports', cents(daily.totals.netSales) - cents(profit.totals.netSales));
  const { rows: [drawers] } = await db.query(`SELECT COALESCE(sum(m.amount), 0) AS expected FROM sales.cash_sessions k JOIN org.branches b ON b.id = k.branch_id JOIN sales.cash_movements m ON m.cash_session_id = k.id WHERE k.status = 'Closed' AND (k.closed_at AT TIME ZONE b.time_zone)::date BETWEEN $1 AND $2`, scope);
  rule('RC-06 expected cash', sum(cash.items, 'expectedCash') + sum(cash.items, 'expected') - cents(drawers.expected));
  checked += 13;
  const sales = daily.items.reduce((s, r) => s + r.saleCount, 0);
  return { problems, text: `SAC-09-02: ${checked.toLocaleString('en')} comparisons of the reports with payments, refunds, drawers and stock ledger over ${sales.toLocaleString('en')} sales, ${problems.length} differences.` };
}
