// Checks that a generated or used database keeps the rules of the system: node verify.mjs [--db perf_mvp]
import { pathToFileURL } from 'node:url';
import { scalar, withDb } from './lib.mjs';

// Each query counts the rows that break the rule.
const RULES = {
  'balance = sum of the ledger (INV-1)': `SELECT count(*) FROM inventory.batches b LEFT JOIN inventory.batch_balances l ON l.batch_id = b.id LEFT JOIN (SELECT batch_id, sum(quantity_delta) AS total, count(*) AS n, max(batch_sequence) AS last FROM inventory.stock_movements GROUP BY 1) m ON m.batch_id = b.id
      WHERE l.on_hand IS DISTINCT FROM COALESCE(m.total, 0) OR l.last_movement_sequence IS DISTINCT FROM COALESCE(m.n, 0) OR COALESCE(m.last, 0) <> COALESCE(m.n, 0)`,
  'every balance after a movement is right': `SELECT count(*) FROM (SELECT balance_after, sum(quantity_delta) OVER (PARTITION BY batch_id ORDER BY batch_sequence) AS total FROM inventory.stock_movements) x WHERE balance_after <> total`,
  'no negative stock': 'SELECT (SELECT count(*) FROM inventory.stock_movements WHERE balance_after < 0) + (SELECT count(*) FROM inventory.batch_balances WHERE on_hand < 0 OR reserved < 0 OR reserved > on_hand)',
  'not more sold than received': `SELECT count(*) FROM (SELECT batch_id FROM inventory.stock_movements GROUP BY batch_id HAVING sum(quantity_delta) FILTER (WHERE quantity_delta > 0) < -COALESCE(sum(quantity_delta) FILTER (WHERE quantity_delta < 0), 0)) x`,
  'status of the batches': `SELECT count(*) FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id JOIN org.branches h ON h.id = b.branch_id
      WHERE b.expiry_date <> (now() AT TIME ZONE h.time_zone)::date AND b.quarantined_at IS NULL AND b.status <> CASE WHEN b.expiry_date <= (now() AT TIME ZONE h.time_zone)::date THEN 'Expired' WHEN l.on_hand = 0 THEN 'Depleted' ELSE 'Active' END`,
  'totals of a sale = its lines': `SELECT count(*) FROM sales.sales s JOIN (SELECT sale_id, sum(gross_amount) AS g, sum(line_discount_amount) AS d, sum(invoice_discount_share) AS i, sum(net_amount) AS n, sum(tax_amount) AS t, sum(total_amount) AS a FROM sales.sale_lines GROUP BY 1) l ON l.sale_id = s.id
      WHERE (s.gross_amount, s.line_discount_total, s.invoice_discount_amount, s.net_amount, s.tax_amount, s.total_amount) IS DISTINCT FROM (g, d, i, n, t, a)`,
  'every sale has lines': 'SELECT count(*) FROM sales.sales s WHERE NOT EXISTS (SELECT 1 FROM sales.sale_lines l WHERE l.sale_id = s.id)',
  'lines = their batches': `SELECT count(*) FROM sales.sale_lines l LEFT JOIN (SELECT sale_line_id, sum(quantity_base_units) AS q, sum(returned_quantity_base_units) AS r FROM sales.sale_line_allocations GROUP BY 1) a ON a.sale_line_id = l.id WHERE (l.quantity_base_units, l.returned_quantity_base_units) IS DISTINCT FROM (a.q, a.r)`,
  'one stock movement for each batch of a line, at its cost': `SELECT (SELECT count(*) FROM sales.sale_line_allocations a JOIN sales.sale_lines l ON l.id = a.sale_line_id FULL JOIN (SELECT * FROM inventory.stock_movements WHERE type = 'Sale') m
      ON m.source_document_id = l.sale_id AND m.source_line_id = l.id AND m.batch_id = a.batch_id AND m.quantity_delta = -a.quantity_base_units AND m.unit_cost = a.unit_cost WHERE a.id IS NULL OR m.id IS NULL)`,
  'payments = total, nothing for a voided sale (RC-01)': `SELECT count(*) FROM sales.sales s LEFT JOIN (SELECT sale_id, sum(amount) AS paid FROM sales.payments GROUP BY 1) p ON p.sale_id = s.id WHERE COALESCE(paid, 0) <> CASE s.status WHEN 'Voided' THEN 0 ELSE s.total_amount END`,
  'refunds = returned lines (RC-02)': `SELECT count(*) FROM sales.sales_returns t WHERE status = 'Completed' AND (refund_total <> (SELECT sum(refund_amount) FROM sales.sales_return_lines n WHERE n.sales_return_id = t.id) OR refund_total <> (SELECT sum(amount) FROM sales.refunds f WHERE f.sales_return_id = t.id))`,
  'cash of a session = its cash payments and refunds': `SELECT count(*) FROM sales.cash_sessions k
      LEFT JOIN (SELECT cash_session_id AS id, sum(amount) AS moved FROM sales.cash_movements WHERE type IN ('SaleCash', 'SaleVoid', 'RefundCash') GROUP BY 1) c USING (id)
      LEFT JOIN (SELECT s.cash_session_id AS id, sum(p.amount) AS paid FROM sales.sales s JOIN sales.payments p ON p.sale_id = s.id WHERE p.method = 'Cash' GROUP BY 1) p USING (id)
      LEFT JOIN (SELECT cash_session_id AS id, sum(amount) AS back FROM sales.refunds WHERE method = 'Cash' GROUP BY 1) r USING (id) WHERE COALESCE(moved, 0) <> COALESCE(paid, 0) - COALESCE(back, 0)`,
  'expected cash of a closed session = its movements (RC-06)': `SELECT count(*) FROM sales.cash_sessions k JOIN (SELECT cash_session_id, sum(amount) AS total FROM sales.cash_movements GROUP BY 1) m ON m.cash_session_id = k.id WHERE status = 'Closed' AND (expected_cash <> total OR expected_cash < 0)`,
  'receipts = their lines and stock movements': `SELECT (SELECT count(*) FROM procurement.goods_receipts r JOIN (SELECT goods_receipt_id, sum(net_amount) AS net FROM procurement.goods_receipt_lines GROUP BY 1) l ON l.goods_receipt_id = r.id WHERE r.total_net_amount <> net)
      + (SELECT count(*) FROM procurement.goods_receipt_lines l JOIN procurement.goods_receipts r ON r.id = l.goods_receipt_id AND r.status = 'Posted' LEFT JOIN inventory.stock_movements m ON m.source_line_id = l.id AND m.type = 'Receipt' AND m.quantity_delta = l.received_base_units AND m.unit_cost = l.effective_unit_cost AND m.batch_id = l.batch_id WHERE m.id IS NULL)`,
  'dispensed = dispensing records': `SELECT count(*) FROM prescriptions.prescription_items i LEFT JOIN (SELECT prescription_item_id, sum(quantity_base_units) AS q FROM prescriptions.dispensing_records GROUP BY 1) d ON d.prescription_item_id = i.id WHERE i.dispensed_quantity_base_units <> COALESCE(q, 0)`,
  'document numbers have no gap and the counters continue after the last': `WITH given AS (
        SELECT invoice_number AS number FROM sales.sales UNION ALL SELECT return_number FROM sales.sales_returns UNION ALL SELECT number FROM procurement.goods_receipts UNION ALL SELECT number FROM prescriptions.prescriptions UNION ALL SELECT number FROM inventory.stock_documents),
      used AS (SELECT split_part(number, '-', 2) AS type, split_part(number, '-', 3)::int AS year, count(*) AS n, max(split_part(number, '-', 4)::int) AS last FROM given WHERE number IS NOT NULL GROUP BY 1, 2)
      SELECT count(*) FROM used u FULL JOIN (SELECT * FROM org.document_sequences WHERE doc_type IN ('INV', 'RET', 'RCV', 'RX', 'OPB', 'ADJ', 'WOF')) s ON s.doc_type = u.type AND s.year = u.year WHERE u.n IS DISTINCT FROM u.last OR u.last IS DISTINCT FROM s.last_value`,
  'every completed sale is in the audit log once': `SELECT count(*) FROM sales.sales s LEFT JOIN (SELECT entity_id, count(*) AS n FROM platform.audit_logs WHERE action = 'SALES.SALE_COMPLETED' GROUP BY 1) a ON a.entity_id = s.id WHERE a.n IS DISTINCT FROM 1`,
};

// The generator loads with foreign keys off, so every one of them is checked here.
async function foreignKeys(db) {
  const { rows } = await db.query(`
    SELECT c.conname, c.conrelid::regclass::text AS child, c.confrelid::regclass::text AS parent,
      ARRAY(SELECT a.attname::text FROM unnest(c.conkey) WITH ORDINALITY k (n, i) JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.n ORDER BY i) AS keys,
      ARRAY(SELECT a.attname::text FROM unnest(c.confkey) WITH ORDINALITY k (n, i) JOIN pg_attribute a ON a.attrelid = c.confrelid AND a.attnum = k.n ORDER BY i) AS refs
    FROM pg_constraint c WHERE c.contype = 'f'`);
  let broken = 0;
  for (const f of rows) {
    const n = await scalar(db, `SELECT count(*) FROM ${f.child} c WHERE ${f.keys.map((k) => `c.${k} IS NOT NULL`).join(' AND ')} AND NOT EXISTS (SELECT 1 FROM ${f.parent} p WHERE ${f.keys.map((k, i) => `p.${f.refs[i]} = c.${k}`).join(' AND ')})`);
    if (n > 0) { console.log(`WRONG  ${n} rows of ${f.child} break ${f.conname}`); broken += n; }
  }
  return [rows.length, broken];
}

export function verify(database) {
  return withDb(async (db) => {
    await db.query("SET work_mem = '192MB'");
    const begin = Date.now();
    let wrong = 0;
    for (const [rule, sql] of Object.entries(RULES)) {
      const n = Number(await scalar(db, sql));
      if (n !== 0) { console.log(`WRONG  ${rule}: ${n}`); wrong++; }
    }
    const [keys, broken] = await foreignKeys(db);
    const { rows } = await db.query(`SELECT (SELECT count(*) FROM catalog.medicines) AS medicines, (SELECT count(*) FROM catalog.medicine_barcodes) AS barcodes, (SELECT count(*) FROM inventory.batches) AS batches, (SELECT count(*) FROM inventory.stock_movements) AS movements,
      (SELECT count(*) FROM sales.sales) AS sales, (SELECT count(*) FROM sales.sale_lines) AS "sale lines", (SELECT count(*) FROM sales.sales_returns) AS returns, (SELECT count(*) FROM procurement.goods_receipts) AS receipts, (SELECT count(*) FROM patients.patients) AS patients,
      (SELECT count(*) FROM prescriptions.prescriptions) AS prescriptions, (SELECT count(*) FROM sales.cash_sessions) AS "cash sessions", (SELECT count(*) FROM platform.audit_logs) AS "audit entries", (SELECT count(*) FROM platform.notifications) AS notifications, pg_size_pretty(pg_database_size(current_database())) AS size`);
    console.log(Object.entries(rows[0]).map(([k, v]) => `${k}: ${v.toLocaleString('en')}`).join(', '));
    console.log(`${Object.keys(RULES).length - wrong} of ${Object.keys(RULES).length} rules hold, ${broken} rows break one of ${keys} foreign keys (${Math.round((Date.now() - begin) / 1000)} s).`);
    return wrong === 0 && broken === 0;
  }, database);
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) process.exitCode = (await verify()) ? 0 : 1;
