// Does an index on sales.sales_returns by business date (SPEC-09 §6.5) help the reports? It is created for the comparison only and
// dropped again. Measures in turns (without, with, without, with …), so that other load on the computer affects both alike.
//   node returns-index.mjs [--db perf_mvp] [--rounds 4]
import { args, config, email, loadBefore, percentile, scalar, scope, signIn, startHost, table, withDb } from './lib.mjs';

const ROUNDS = Number(args.rounds ?? 4);
const INDEX = 'perf_sales_returns_branch_date';
const idle = await loadBefore();
const host = await startHost();
try { await withDb(async (db) => { try { await run(db); } finally { await db.query(`DROP INDEX IF EXISTS sales.${INDEX}`); } }); } finally { await host.stop(); }

async function run(db) {
  const { org, branch, url, today } = await scope(db);
  const accountant = await signIn(email('accountant'));
  const day = (n) => new Date(Date.parse(`${today}T00:00:00Z`) - n * 86_400_000).toISOString().slice(0, 10);
  const returns = await scalar(db, 'SELECT count(*) FROM sales.sales_returns');
  console.log(`${config.database}: ${returns.toLocaleString('en')} returns, ${(await scalar(db, 'SELECT count(*) FROM sales.sales')).toLocaleString('en')} sales`);
  const periods = { '1 year': [day(364), today], '31 days': [day(30), today], '1 day': [day(1), day(1)] };
  // The parts of the reports that read returns (SalesReporting.cs).
  const parts = {
    returned: (f, t) => `SELECT t.business_date, sum(n.refund_amount) FROM sales.sales_returns t JOIN sales.sales_return_lines n ON n.sales_return_id = t.id JOIN sales.sale_lines l ON l.id = n.sale_line_id
      WHERE t.organization_id = '${org}' AND t.branch_id = '${branch}' AND t.status = 'Completed' AND t.business_date BETWEEN '${f}' AND '${t}' GROUP BY 1`,
    refunded: (f, t) => `SELECT t.business_date, sum(f.amount) FROM sales.sales_returns t JOIN sales.refunds f ON f.sales_return_id = t.id WHERE t.organization_id = '${org}' AND t.branch_id = '${branch}' AND t.status = 'Completed' AND t.business_date BETWEEN '${f}' AND '${t}' GROUP BY 1`,
  };
  const reports = { 'daily sales': 'sales/daily', profit: 'profit' };
  const results = { without: {}, with: {} };
  const add = (kind, name, value) => (results[kind][name] ??= []).push(value);
  for (let round = 0; round < ROUNDS * 2; round++) {
    const kind = round % 2 ? 'with' : 'without';
    await db.query(`DROP INDEX IF EXISTS sales.${INDEX}`);
    if (kind === 'with') await db.query(`CREATE INDEX ${INDEX} ON sales.sales_returns (organization_id, branch_id, business_date)`);
    await db.query('ANALYZE sales.sales_returns');
    for (const [period, [from, to]] of Object.entries(periods)) {
      for (const [name, sql] of Object.entries(parts)) {
        for (let i = 0; i < 5; i++) {
          const lines = (await db.query(`EXPLAIN (ANALYZE, BUFFERS) ${sql(from, to)}`)).rows.map((r) => r['QUERY PLAN']);
          add(kind, `${period}, ${name}: ms`, Number(/Execution Time: ([\d.]+)/.exec(lines.at(-1))[1]));
          if (i === 4) {
            const blocks = /Buffers: shared (?:hit=(\d+))?(?: ?read=(\d+))?/.exec(lines.find((l) => l.includes('Buffers:')));
            results[kind][`${period}, ${name}: blocks`] = Number(blocks[1] ?? 0) + Number(blocks[2] ?? 0);
            results[kind][`${period}, ${name}: scan`] = lines.find((l) => /sales_returns|perf_sales/.test(l)).trim().replace(/^->\s*/, '').replace(/\s*\(.*/, '');
          }
        }
      }
      for (const [name, address] of Object.entries(reports)) {
        for (let i = 0; i < 12; i++) { const { ms } = await accountant.get(`${url}/reports/${address}?from=${from}&to=${to}`); if (i >= 2) add(kind, `${period}, ${name}: ms`, ms); }
      }
    }
  }
  const p = (kind, key, n) => percentile(results[kind][key], n).toFixed(1);
  const rows = [];
  for (const period of Object.keys(periods)) {
    for (const name of Object.keys(parts)) {
      const key = `${period}, ${name}`;
      rows.push([`Query of ${name}`, period, `${results.without[`${key}: scan`]} (${results.without[`${key}: blocks`]} blocks)`, p('without', `${key}: ms`, 50), p('without', `${key}: ms`, 95), `${results.with[`${key}: scan`]} (${results.with[`${key}: blocks`]} blocks)`, p('with', `${key}: ms`, 50), p('with', `${key}: ms`, 95)]);
    }
    for (const name of Object.keys(reports)) { const key = `${period}, ${name}: ms`; rows.push([`Report ${name} (API)`, period, '', p('without', key, 50), p('without', key, 95), '', p('with', key, 50), p('with', key, 95)]); }
  }
  console.log(table(rows, ['What', 'Period', 'Without: access', 'p50 ms', 'p95 ms', 'With: access', 'p50 ms', 'p95 ms']));
  console.log(`${ROUNDS} rounds each; API ${ROUNDS * 10} samples, queries ${ROUNDS * 5}. CPU load before the start ${idle}%.`);
}
