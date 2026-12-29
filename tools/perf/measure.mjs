// Measures the API of the Release host over HTTP and compares it with the limits of docs/test-plans/PERFORMANCE-TEST-PLAN.md.
//   node measure.mjs [--db perf_mvp] [--build] [--seconds 25] [--full] [--serial]
// Exit code 1 when a limit is missed or an answer was not the expected one. --full adds goods receipts of 100 and 500 lines.
// --serial runs with max_parallel_workers_per_gather = 0 in this database: see PERFORMANCE-RESULTS.md §4.
// --pause 1 lets a cashier wait 1 second on average before each step, still many times faster than at a real counter; without it they never wait. The two users in the office never do.
// Needs a database of generate.mjs and sells from its stock; it can run many times on one database.
//
// All times are measured by the client: they contain the way through the network stack and reading the answer, so they are a
// little longer than the "server time" of the limits.
import fs from 'node:fs';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { args, buildHost, config, cpuLoad, email, loadBefore, loadReport, machine, openDrawer, out, percentile, random, scalar, scope, signIn, startHost, table, withDb } from './lib.mjs';
import { reportFigures } from './figures.mjs';

const SECONDS = Number(args.seconds ?? 25);
const PAUSE = Number(args.pause ?? 0) * 1000; // on average, before each step of a cashier
const CASHIERS = 5; // the MVP profile of the plan: 5 cashiers in a branch

/** What the plan and the specifications allow, in milliseconds. */
const LIMITS = {
  search: ['PT-01', 'POS search: name, generic name, Arabic, typing errors', { p95: 300 }],
  catalogSearch: ['PT-01', 'Catalog search', { p95: 300, p99: 600 }],
  barcode: ['PT-02', 'POS barcode lookup', { p95: 100 }],
  quote: ['PT-03', 'Quote, 1 to 7 lines', { p95: 300 }],
  quote50: ['PT-03', 'Quote, 50 lines', { p95: 300 }],
  sale: ['PT-04', 'Sale completion, 1 to 7 lines', { p95: 800, p99: 1500 }],
  sale20: ['PT-04', 'Sale completion, 20 lines', { p95: 800, p99: 1500 }],
  fefo: ['PT-05', 'FEFO allocation, 10 lines with 50 batches each', { p95: 50 }],
  stock: ['PT-06', 'Stock list, first page', { p95: 500 }],
  card: ['PT-06', 'Stock card and ledger, first page', { p95: 300 }],
  lists: ['PT-08', 'Lists: sales, medicines, batches, receipts, suppliers, returns, sessions', { p95: 500 }],
  details: ['PT-08', 'Details: sale, medicine, batch, patient, prescription', { p95: 500 }],
  dailyYear: ['PT-09', 'Report: daily sales, 1 year', { p95: 5000 }],
  profitYear: ['PT-09', 'Report: gross profit by day, 1 year', { p95: 5000 }],
  profitMedicineYear: ['PT-09', 'Report: gross profit by medicine, 1 year', { p95: 5000 }],
  cashYear: ['PT-09', 'Report: cash reconciliation, 1 year', { p95: 5000 }],
  valuation: ['PT-09', 'Report: valuation by batch', { p95: 5000 }],
  expiry: ['PT-09', 'Report: near expiry', { p95: 5000 }],
  month: ['NFR-09-001', 'Reports: daily sales and profit, 31 days', { p95: 1500 }],
  csv: ['NFR-09-010', 'Report as CSV: near expiry, up to 5,000 rows', { p95: 5000 }],
  dashboard: ['NFR-09-002', 'Dashboard of the branch', { p95: 1000 }],
  analysisYear: ['PT-09', 'Report: sales by medicine, 1 year', { p95: 5000 }],
  cashiersYear: ['PT-09', 'Report: sales by cashier, 1 year', { p95: 5000 }],
  returnsYear: ['PT-09', 'Report: returns, 1 year', { p95: 5000 }],
  purchasesYear: ['PT-09', 'Report: purchases by medicine, 1 year', { p95: 5000 }],
  operatingYear: ['PT-09', 'Report: operating summary, 1 year', { p95: 5000 }],
  taxYear: ['PT-09', 'Report: tax summary, 1 year', { p95: 5000 }],
  lossesYear: ['PT-09', 'Report: losses, 1 year', { p95: 5000 }],
  rollForwardYear: ['PT-09', 'Report: changes of the stock value, 1 year', { p95: 5000 }],
  valuationPast: ['NFR-04-012', 'Report: valuation of a day 6 months ago', { p95: 5000 }],
  abcYear: ['PT-09', 'Report: ABC analysis, 1 year', { p95: 5000 }],
  trendYear: ['PT-09', 'Report: sales by week, 1 year and the year before', { p95: 5000 }],
  slowMoving: ['PT-09', 'Report: slow-moving stock, 30 days', { p95: 5000 }],
  expiryForecast: ['PT-09', 'Report: expected expiry loss', { p95: 5000 }],
  zReport: ['PT-10', 'Z-report of a session with 1,000 sales', { p95: 2000 }],
  history: ['PT-11', 'Sales history search', { p95: 500 }],
  patients: ['PT-12', 'Patient search', { p95: 300 }],
  allergies: ['PT-13', 'Allergy check, 50 medicines', { p95: 200 }],
  prescriptions: ['PT-14', 'Prescription list', { p95: 500 }],
  context: ['NFR-08-007', 'Dispensing context, 10 items', { p95: 500 }],
  audit: ['PT-15', 'Audit search, 31 days', { p95: 2000 }],
  unread: ['PT-16', 'Notifications: unread count', { p95: 100 }],
  notifications: ['PT-16', 'Notifications: list', { p95: 300 }],
  returned: ['NFR-06-014', 'Return creation', { p95: 800 }],
  voided: ['NFR-06-014', 'Void', { p95: 800 }],
  rxSale: ['PT-04', 'Sale completion, 10 prescription lines', { p95: 800, p99: 1500 }],
  rxOverhead: ['TS-08-073', 'What 10 prescription lines add to a sale (pairs)', { p95: 150 }],
  ...(args.full ? { receipt100: ['NFR-05-001', 'Goods receipt posting, 100 lines', { p95: 2000 }], receipt500: ['NFR-05-001', 'Goods receipt posting, 500 lines', { p95: 6000 }] } : {}),
};

const samples = Object.fromEntries(Object.keys(LIMITS).map((k) => [k, []]));
let recording = false;
const problems = [];
const slowest = {}; // the slowest request of each operation, to find the reason for a missed limit

/** Keeps the time of an answer, if it is the expected one. */
function note(name, answer, expected = 200, what = '') {
  if (answer.status !== expected) problems.push(`${name}: ${answer.status} ${answer.text.slice(0, 200)}`);
  else if (recording) {
    samples[name].push(answer.ms);
    if (answer.ms > (slowest[name]?.ms ?? 0)) slowest[name] = { ms: Math.round(answer.ms), what };
  }
  return answer;
}

if (args.build) buildHost();
const idle = await loadBefore();
const total = cpuLoad();
const SETTING = `ALTER DATABASE ${config.database}`;
if (args.serial) await withDb((db) => db.query(`${SETTING} SET max_parallel_workers_per_gather = 0`));
let load;
try {
  const host = await startHost();
  try { await withDb(run); } finally { await host.stop(); }
} finally {
  if (args.serial) await withDb((db) => db.query(`${SETTING} RESET max_parallel_workers_per_gather`));
}
console.log(await loadReport(idle, load));

async function run(db) {
  const { url, today, branch } = await scope(db);
  const dice = random(20261225);
  const pick = (list) => list[Math.floor(dice() * list.length)];

  // ---------- users and data
  const names = ['owner', 'manager', 'pharmacist', 'accountant', 'inventory', ...Array.from({ length: CASHIERS }, (_, i) => `load0${i + 1}`)];
  const user = {};
  const cold = {};
  for (const name of names) user[name] = await signIn(email(name));
  const cashiers = names.slice(5).map((n) => user[n]);
  for (const c of [...cashiers, user.pharmacist, user.manager]) c.drawer = await openDrawer(c, url);

  const rows = async (sql, ...values) => (await db.query(sql, values)).rows;
  // Medicines with enough stock for this run. `packs` counts down here, so that no sale is refused.
  const shelf = await rows(`SELECT m.id, m.trade_name_en AS en, m.trade_name_ar AS ar, m.generic_name AS generic, b.normalized_code AS barcode, floor(s.sellable / m.pack_size)::int AS packs, s.batches::int
    FROM catalog.medicines m JOIN catalog.medicine_barcodes b ON b.medicine_id = m.id AND b.is_primary
    JOIN (SELECT b.medicine_id, sum(l.on_hand) AS sellable, count(*) AS batches FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id WHERE b.expiry_date > $1::date + 30 AND l.on_hand > 0 GROUP BY 1) s ON s.medicine_id = m.id
    WHERE m.prescription_class = 'OTC' AND s.sellable >= m.pack_size * 4 ORDER BY m.id`, today);
  const deep = shelf.filter((m) => m.batches >= 50);
  const common = shelf.filter((m) => m.batches < 50);
  if (common.length < 500 || deep.length < 10) throw new Error('Too little stock is left. Generate the database again.');
  const cart = (n, from = common) => {
    const chosen = new Map();
    for (let tries = 0; chosen.size < n && tries < 10_000; tries++) { const m = pick(from); if (m.packs > 0 && !chosen.has(m.id)) { m.packs--; chosen.set(m.id, m); } }
    return [...chosen.values()];
  };
  const lines = (medicines, items) => medicines.map((m, i) => ({ medicineId: m.id, unit: 'Pack', quantity: 1, ...(items ? { prescriptionItemId: items[i] } : {}) }));
  const quoteOf = (who, l) => who.raw('POST', `${url}/pos/quote`, { lines: l });
  const pay = (who, l, amount, extra = {}) => who.once(`${url}/sales`, { cashSessionId: who.drawer, lines: l, payments: [{ method: 'Cash', tenderedAmount: amount }], expectedTotal: amount, ...extra });

  // What a cashier types for a medicine: the beginning of a word, a full name, a typing error, the generic name, Arabic.
  const typed = (m) => {
    const [first, second] = m.en.split(' ');
    return pick([first.slice(0, 2 + Math.floor(dice() * 4)), first, `${first} ${second.slice(0, 2)}`, m.en, first.slice(0, 3) + first.slice(4), m.generic.slice(0, 5), ...(m.ar ? [m.ar.split(' ')[0].slice(0, 4), m.ar] : [])]);
  };

  // ---------- the first requests after the start, which compile code and fill caches
  {
    const m = cart(2);
    cold['first search'] = note('search', await cashiers[0].raw('GET', `${url}/pos/medicines/search?q=pan`)).ms;
    const q = note('quote', await quoteOf(cashiers[0], lines(m)));
    cold['first quote'] = q.ms;
    cold['first sale'] = note('sale', await pay(cashiers[0], lines(m), q.json.totalAmount), 201).ms;
    cold['first report'] = note('dailyYear', await user.accountant.raw('GET', `${url}/reports/sales/daily?preset=Last30Days`)).ms;
  }

  // ---------- 5 cashiers at the same time, without a pause between their requests, while others work in the office
  const sold = [];
  const think = () => PAUSE && new Promise((resolve) => setTimeout(resolve, dice() * 2 * PAUSE));
  async function cashier(me, end) {
    while (Date.now() < end) {
      const medicines = cart(1 + Math.floor(dice() ** 1.5 * 7));
      for (const m of medicines) {
        await think();
        if (dice() < 0.5) note('barcode', await me.raw('GET', `${url}/pos/medicines/by-barcode/${m.barcode}`));
        else note('search', await me.raw('GET', `${url}/pos/medicines/search?q=${encodeURIComponent(typed(m))}`));
      }
      const l = lines(medicines);
      const q = note('quote', await quoteOf(me, l));
      if (q.status !== 200) continue;
      await think();
      const done = note('sale', await pay(me, l, q.json.totalAmount), 201);
      if (done.status === 201) sold.push({ by: me, sale: done.json });
    }
  }

  const days = (n) => new Date(Date.parse(`${today}T00:00:00Z`) - n * 86_400_000).toISOString().slice(0, 10);
  const one = async (sql) => (await rows(sql))[0].id;
  const [aSale, aBatch, aPatient, aPrescription] = [await one('SELECT id FROM sales.sales ORDER BY completed_at LIMIT 1 OFFSET 5000'), await one('SELECT id FROM inventory.batches LIMIT 1 OFFSET 900'),
    await one('SELECT id FROM patients.patients LIMIT 1 OFFSET 900'), await one('SELECT id FROM prescriptions.prescriptions LIMIT 1 OFFSET 900')];
  const popular = await rows('SELECT medicine_id AS id FROM inventory.stock_movements GROUP BY 1 ORDER BY count(*) DESC LIMIT 20');
  const office = [
    () => ['stock', user.manager, `${url}/inventory/stock?pageSize=25${pick(['', '&search=pan', '&sort=-onHandValue', '&nearExpiry=true', '&page=20'])}`],
    () => ['card', user.manager, pick([`${url}/inventory/medicines/${pick(popular).id}/stock-card`, `${url}/inventory/movements?newestFirst=true`])],
    () => ['lists', user.manager, pick([`${url}/sales`, '/api/v1/catalog/medicines', '/api/v1/catalog/medicines?sort=-tradeNameEn&page=50', `${url}/inventory/batches`, `${url}/goods-receipts`, '/api/v1/suppliers', `${url}/sales-returns`, `${url}/cash-sessions`])],
    () => ['details', user.pharmacist, pick([`${url}/sales/${aSale}`, `/api/v1/catalog/medicines/${pick(common).id}`, `${url}/inventory/batches/${aBatch}`, `/api/v1/patients/${aPatient}`, `${url}/prescriptions/${aPrescription}`])],
    () => ['history', user.manager, `${url}/sales?${pick([`from=${days(365)}&to=${today}`, `from=${days(200)}&to=${days(170)}&paymentMethod=Card`, `from=${days(365)}&to=${today}&medicineId=${pick(popular).id}`, 'invoiceNumber=004321', `from=${days(365)}&to=${today}&minTotal=900&sort=-totalAmount`, `from=${days(365)}&to=${today}&page=500`])}`],
    () => ['prescriptions', user.pharmacist, `${url}/prescriptions${pick(['', '?status=Verified', `?dateFrom=${days(60)}&dateTo=${today}`, '?hasRemaining=true', '?page=100'])}`],
    () => ['catalogSearch', user.inventory, `/api/v1/catalog/medicines/search?q=${encodeURIComponent(typed(pick(common)))}&branchId=${branch}`],
    () => ['audit', user.manager, `/api/v1/audit/logs?from=${days(30)}&to=${today}${pick(['&eventCodes=SALES.SALE_VOIDED', '&entityType=Sale', '&eventCodes=SALES.SALE_COMPLETED', '&category=Sales'].slice(0, 3))}`],
    () => ['unread', user.manager, '/api/v1/notifications/unread-count'],
    () => ['notifications', user.manager, `/api/v1/notifications${pick(['', '?status=Unread', '?type=LOW_STOCK'])}`],
  ];
  async function backOffice(end) {
    for (let i = 0; Date.now() < end; i++) {
      const [name, who, address] = office[i % office.length]();
      note(name, await who.raw('GET', address), 200, address.replace(/^\/api\/v1(\/branches\/[^/]+)?/, ''));
    }
  }
  const round = async (seconds) => { const end = Date.now() + seconds * 1000; await Promise.all([...cashiers.map((c) => cashier(c, end)), backOffice(end), backOffice(end)]); };

  await round(8); // warm-up, not measured
  recording = true;
  const before = sold.length;
  await round(SECONDS);
  const rate = (sold.length - before) / SECONDS;

  // ---------- one user at a time
  const repeat = async (n, work) => { for (let i = 0; i < n; i++) await work(i); };
  await repeat(40, async () => note('fefo', await user.manager.raw('POST', `${url}/inventory/fefo-preview`, { lines: cart(10, deep).map((m, i) => ({ lineKey: String(i), medicineId: m.id, quantity: 25 })) })));
  await repeat(40, async () => note('quote50', await quoteOf(pick(cashiers), lines(cart(50)))));
  await repeat(40, async (i) => {
    const [me, l] = [cashiers[i % CASHIERS], lines(cart(20))];
    const q = await quoteOf(me, l);
    note('sale20', await pay(me, l, q.json.totalAmount), 201);
  });

  // TS-08-073: the same cart with and without a prescription, by the same pharmacist, in turns. The medicines need no prescription,
  // because the comparison sale would be refused otherwise; the validation of linked lines is the same for them.
  const pairs = [];
  const prescriber = await one('SELECT id FROM prescriptions.prescribers LIMIT 1');
  const patient = await one("SELECT id FROM patients.patients WHERE allergy_status <> 'HasAllergies' LIMIT 1");
  recording = false;
  await repeat(45, async () => {
    const medicines = cart(10);
    medicines.forEach((m) => { m.packs--; });
    const at = `${url}/prescriptions`;
    const created = await user.pharmacist.once(at, { patientId: patient, prescriberId: prescriber, prescriptionDate: today, items: medicines.map((m) => ({ medicineId: m.id, prescribedQuantity: 1, prescribedUnit: 'Pack' })) });
    if (created.status !== 201) throw new Error(`Prescription: ${created.text}`);
    const items = created.json.items.map((i) => i.id);
    const submitted = await user.pharmacist.post(`${at}/${created.json.id}/submit`, undefined, { 'If-Match': created.etag });
    await user.pharmacist.post(`${at}/${created.json.id}/verify`, { checklistVersion: 1, checklist: { prescriberAndDateLegible: true, patientIdentityMatches: true, attachmentMatchesItems: false }, itemAcknowledgements: items.map((itemId) => ({ itemId, verified: true })) }, { 'If-Match': submitted.etag });
    pairs.push({ id: created.json.id, medicines, items: new Map(created.json.items.map((i) => [i.medicineId ?? i.medicine?.id, i.id])) });
  });
  await repeat(pairs.length, async (i) => {
    recording = i >= 5; // the first pairs warm this path up
    const p = pairs[i];
    note('context', await user.pharmacist.raw('GET', `${url}/prescriptions/${p.id}/dispensing-context`));
    const plain = lines(p.medicines);
    const linked = lines(p.medicines, p.medicines.map((m) => p.items.get(m.id)));
    const amount = (await quoteOf(user.pharmacist, plain)).json.totalAmount;
    const sell = { plain: () => pay(user.pharmacist, plain, amount), linked: async () => note('rxSale', await pay(user.pharmacist, linked, amount, { patientId: patient }), 201) };
    const ms = {};
    for (const kind of i % 2 ? ['plain', 'linked'] : ['linked', 'plain']) { const done = await sell[kind](); if (done.status !== 201) problems.push(`${kind}: ${done.text.slice(0, 200)}`); ms[kind] = done.ms; }
    if (recording) samples.rxOverhead.push(ms.linked - ms.plain);
  });
  recording = true;

  // Returns and voids of sales that were just made.
  // Slow cashiers may not have sold the 80 invoices that are returned and voided now.
  while (sold.length < 80) {
    const [me, l] = [cashiers[sold.length % CASHIERS], lines(cart(2))];
    const q = await quoteOf(me, l);
    const done = await pay(me, l, q.json.totalAmount);
    if (done.status !== 201) throw new Error(`Sale: ${done.text.slice(0, 300)}`);
    sold.push({ by: me, sale: done.json });
  }
  const today0 = sold.filter((s) => s.sale.status === 'Completed').slice(-80);
  await repeat(40, async (i) => {
    const { by, sale } = today0[i];
    note('returned', await by.once(`${url}/sales-returns`, { saleId: sale.id, cashSessionId: by.drawer, lines: [{ saleLineId: sale.lines[0].id, quantityBaseUnits: sale.lines[0].quantityBaseUnits }], reason: 'Customer changed mind' }), 201);
  });
  await repeat(40, async (i) => note('voided', await user.manager.once(`${url}/sales/${today0[40 + i].sale.id}/void`, { reason: 'Wrong customer cart scanned' })));

  // Patient searches are limited to 60 a minute for each user, so several users take turns.
  const people = await rows("SELECT full_name AS name, right(mobile_phone_e164, 6) AS phone, patient_code AS code FROM patients.patients ORDER BY md5(id::text) LIMIT 200");
  await repeat(200, async (i) => {
    const p = people[i];
    const q = pick([`q=${encodeURIComponent(p.name.split(' ')[0])}`, `q=${encodeURIComponent(p.name.split(' ').slice(0, 2).join(' '))}`, `phone=${p.phone}`, `code=${p.code}`]);
    note('patients', await [user.pharmacist, ...cashiers][i % (CASHIERS + 1)].raw('GET', `/api/v1/patients?${q}`));
  });
  const allergic = await rows("SELECT id FROM patients.patients WHERE allergy_status = 'HasAllergies' LIMIT 50");
  await repeat(100, async (i) => note('allergies', await user.pharmacist.raw('POST', `${url}/patients/${allergic[i % 50].id}/allergy-checks`, { medicineIds: cart(50).map((m) => { m.packs++; return m.id; }) })));

  const year = `from=${days(364)}&to=${today}`;
  const report = (name, address) => repeat(20, async () => note(name, await user.accountant.raw('GET', `${url}/reports/${address}`)));
  await report('dailyYear', `sales/daily?${year}&pageSize=100`);
  await report('profitYear', `profit?${year}`);
  await report('profitMedicineYear', `profit?${year}&groupBy=medicine`);
  await report('cashYear', `cash-reconciliation?${year}`);
  await report('valuation', 'inventory/valuation?groupBy=batch');
  await report('expiry', 'inventory/near-expiry');
  await report('month', `sales/daily?from=${days(30)}&to=${today}`);
  await report('month', `profit?from=${days(30)}&to=${today}`);
  // As many days as give at most the 5,000 rows that a file can have.
  const csvDays = await scalar(db, `SELECT COALESCE(max(days), 1) FROM (SELECT b.expiry_date - $1::date AS days, count(*) OVER (ORDER BY b.expiry_date) AS n FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id WHERE l.on_hand > 0) x WHERE n <= 5000 AND days BETWEEN 1 AND 730`, [today]);
  await report('csv', `inventory/near-expiry?format=csv&lang=ar&days=${csvDays}`);
  // Added with V1. The owner may see all of them.
  const v1 = (name, address) => repeat(20, async () => note(name, await user.owner.raw('GET', `${url}/${address}`), 200, address));
  await v1('dashboard', 'dashboard');
  await v1('analysisYear', `reports/sales/analysis?${year}&groupBy=medicine`);
  await v1('cashiersYear', `reports/sales/analysis?${year}&groupBy=cashier`);
  await v1('returnsYear', `reports/sales/returns?${year}`);
  await v1('purchasesYear', `reports/purchases?${year}&groupBy=medicine`);
  await v1('operatingYear', `reports/operating-summary?${year}`);
  await v1('taxYear', `reports/tax-summary?${year}`);
  await v1('lossesYear', `reports/inventory/losses?${year}`);
  await v1('rollForwardYear', `reports/inventory/roll-forward?${year}`);
  await v1('valuationPast', `reports/inventory/valuation?asOf=${days(182)}`);
  await v1('abcYear', `reports/analytics/abc?${year}`);
  await v1('trendYear', `reports/analytics/sales-trend?${year}&granularity=week`);
  await v1('slowMoving', 'reports/analytics/slow-moving?slowMovingDays=30');
  await v1('expiryForecast', 'reports/analytics/expiry-forecast');
  const peak = await one("SELECT cash_session_id AS id FROM sales.sales GROUP BY 1 ORDER BY count(*) FILTER (WHERE cashier_name = 'Perf Peak') DESC LIMIT 1");
  await repeat(20, async () => note('zReport', await user.manager.raw('GET', `${url}/cash-sessions/${peak}/report`)));

  if (args.full) {
    for (const [name, size, n] of [['receipt100', 100, 10], ['receipt500', 500, 5]]) {
      await repeat(n, async () => {
        const supplier = await one('SELECT id FROM procurement.suppliers LIMIT 1');
        const draft = await user.inventory.once(`${url}/goods-receipts`, { supplierId: supplier, supplierDeliveryDate: today, lines: Array.from({ length: size }, (_, i) => ({ medicineId: common[(i * 3) % common.length].id, batchNumber: `R${randomUUID().slice(0, 12)}`, expiryDate: '01/2030', paidPacks: 5, bonusPacks: 0, unitCostPerPack: 10, discountPercent: 0 })) });
        if (draft.status !== 201) throw new Error(`Receipt: ${draft.text.slice(0, 500)}`);
        note(name, await user.inventory.once(`${url}/goods-receipts/${draft.json.id}/post`, {}));
      });
    }
  }
  recording = false;

  const reconciled = await user.owner.post('/api/v1/inventory/reconciliation-runs');
  if (reconciled.json.openFindings !== 0) problems.push(`Reconciliation: ${reconciled.json.openFindings} findings`);
  const figures = await reportFigures(db, user.accountant, url, days(364), today);
  problems.push(...figures.problems);

  // ---------- the result
  const missed = [];
  const result = Object.entries(LIMITS).map(([name, [id, text, limit]]) => {
    const s = samples[name];
    const p = (n) => percentile(s, n);
    const ok = s.length > 0 && Object.entries(limit).every(([k, v]) => p(Number(k.slice(1))) <= v);
    if (!ok) missed.push(`${text}${slowest[name]?.what ? `, slowest: ${slowest[name].what}` : ''}`);
    return { id, text, samples: s.length, limit, p50: p(50), p95: p(95), p99: p(99), max: Math.max(...s), ok };
  });
  const ms = (v) => (v < 10 ? v.toFixed(1) : Math.round(v).toString());
  console.log(table(result.map((r) => [r.id, r.text, r.samples, `≤ ${r.limit.p95}`, ms(r.p95), ms(r.p50), r.samples >= 100 ? `${ms(r.p99)}${r.limit.p99 ? ` (≤ ${r.limit.p99})` : ''}` : '–', ms(r.max), r.ok ? 'met' : 'MISSED']),
    ['Id', 'Operation', 'Samples', 'Limit p95 ms', 'p95', 'p50', 'p99', 'Slowest', 'Result']));
  load = total();
  const volume = await rows('SELECT (SELECT count(*) FROM sales.sales) AS sales, (SELECT count(*) FROM inventory.stock_movements) AS movements, (SELECT count(*) FROM inventory.batches) AS batches, (SELECT count(*) FROM catalog.medicines) AS medicines');
  console.log(`\n${figures.text}`);
  console.log(`Reconciliation of ${reconciled.json.batchesChecked.toLocaleString('en')} batches: ${reconciled.json.openFindings} findings in ${ms(reconciled.ms)} ms (limit 30 minutes).`);
  console.log(`Parallel workers for one statement: ${await scalar(db, 'SHOW max_parallel_workers_per_gather')}.`);
  console.log(`${CASHIERS} cashiers ${PAUSE ? `with ${PAUSE / 1000} s before each step` : 'without pauses'}: ${rate.toFixed(1)} sales a second. After a cold start: ${Object.entries(cold).map(([k, v]) => `${k} ${ms(v)} ms`).join(', ')}.`);
  console.log(`${machine()}; ${(await scalar(db, 'SELECT version()')).split(' on ')[0]}; ${JSON.stringify(volume[0])}`);
  fs.writeFileSync(path.join(out, 'measure.json'), JSON.stringify({ at: new Date(), database: config.database, idle, load, rate, cold, result, slowest, volume: volume[0] }, null, 1));
  if (problems.length) console.log(`\n${problems.length} unexpected answers:\n${[...new Set(problems)].slice(0, 10).join('\n')}`);
  console.log(missed.length || problems.length ? `\nFAILED: ${missed.length} limits missed${missed.length ? ` (${missed.join('; ')})` : ''}, ${problems.length} unexpected answers.` : '\nAll limits are met.');
  process.exitCode = missed.length || problems.length ? 1 : 0;
}
