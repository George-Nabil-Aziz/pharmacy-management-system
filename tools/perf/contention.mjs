// Contention test of docs/test-plans/PERFORMANCE-TEST-PLAN.md §6: many cashiers sell the same last units at the same time.
//   node contention.mjs [--db perf_mvp] [--cashiers 20] [--seconds 30] [--rounds 40] [--pause 1]
// 20 cashiers work in one branch, which is the density of the plan (200 cashiers in 10 branches).
// The plan expects one sale a minute from each cashier (§3). With --pause 1 (seconds, on average) it is about 60 times as much; with
// --pause 0 every cashier sends the next sale at once, which shows how much one branch can take. The limits are the same for both.
//  1. The last unit: 1 pack left, every cashier sells it in the same moment. Exactly one sale may succeed.
//  2. Hot items: 10 medicines with 3 batches each run out while 30% of the carts want them, in random order of the lines; 1% of the
//     sales are sent twice with the same Idempotency-Key.
// Afterwards the whole database is checked. Exit code 1 when an assertion of the plan does not hold.
import { randomUUID } from 'node:crypto';
import { args, connect, cpuLoad, email, LOAD_USERS, loadBefore, loadReport, openDrawer, percentile, random, scalar, scope, signIn, sleep, startHost, table, withDb } from './lib.mjs';
import { verify } from './verify.mjs';

const CASHIERS = Math.min(LOAD_USERS, Number(args.cashiers ?? 20));
const SECONDS = Number(args.seconds ?? 30);
const ROUNDS = Number(args.rounds ?? 40);
const PAUSE = Number(args.pause ?? 1);

const idle = await loadBefore();
const host = await startHost();
let failed = 0;
let cpu;
const check = (ok, text) => { console.log(`${ok ? 'ok    ' : 'FAILED'} ${text}`); if (!ok) failed++; };
try { await withDb(run); } finally { await host.stop(); }
console.log(await loadReport(idle, cpu));
if (!(await verify())) failed++;
console.log(failed ? `\nFAILED: ${failed} assertions do not hold.` : '\nEvery assertion holds.');
process.exitCode = failed ? 1 : 0;

async function run(db) {
  const { url, org, today } = await scope(db);
  const dice = random(7);
  const owner = await signIn(email('owner'));
  const cashiers = [];
  for (let i = 1; i <= CASHIERS; i++) {
    const c = await signIn(email(`load${String(i).padStart(2, '0')}`));
    c.drawer = await openDrawer(c, url);
    cashiers.push(c);
  }

  // New medicines, so that the test can run many times. Their stock comes in through the API as an opening balance.
  const category = await scalar(db, 'SELECT id FROM catalog.medicine_categories WHERE organization_id = $1 LIMIT 1', [org]);
  const form = await scalar(db, "SELECT id FROM catalog.dosage_forms WHERE organization_id = $1 AND code = 'TABLET'", [org]);
  const run = randomUUID().slice(0, 8);
  const medicine = async (name) => (await owner.post('/api/v1/catalog/medicines', { tradeNameEn: `Contention ${run} ${name}`, categoryId: category, dosageFormId: form, packSize: 1, baseUnitNameEn: 'piece', allowSplitPack: false, prescriptionClass: 'OTC', price: { packPrice: 10 } })).json.id;
  const [last, hot] = [[], []];
  for (let i = 0; i < ROUNDS; i++) last.push(await medicine(`last ${i}`));
  for (let i = 0; i < 10; i++) hot.push(await medicine(`hot ${i}`));
  const HOT_UNITS = 3 * 40;
  const draft = await owner.post(`${url}/inventory/opening-balances`, { lines: [
    ...last.map((medicineId) => ({ medicineId, batchNumber: 'L1', expiry: '12/2030', unitCost: 5, units: 1 })),
    ...hot.flatMap((medicineId) => [1, 2, 3].map((n) => ({ medicineId, batchNumber: `H${n}`, expiry: `0${n}/2030`, unitCost: 5, units: 40 }))),
  ] });
  const posted = await owner.once(`${url}/inventory/opening-balances/${draft.json.id}/post`);
  if (posted.status !== 200) throw new Error(posted.text);
  const { rows: shelf } = await db.query(`SELECT m.id, sum(l.on_hand / m.pack_size)::int AS packs FROM catalog.medicines m JOIN inventory.batches b ON b.medicine_id = m.id JOIN inventory.batch_balances l ON l.batch_id = b.id
    WHERE m.prescription_class = 'OTC' AND b.expiry_date > $1::date + 30 AND m.trade_name_en NOT LIKE 'Contention%' GROUP BY m.id HAVING sum(l.on_hand / m.pack_size) >= 10 ORDER BY m.id`, [today]);

  const deadlocks = () => scalar(db, 'SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()');
  const [salesBefore, deadlocksBefore] = [await scalar(db, 'SELECT count(*) FROM sales.sales'), await deadlocks()];
  const accepted = new Map(); // sale id → how many answers named it
  const answers = {};
  const times = { last: [], hot: [], other: [], refused: [] };
  const sell = async (me, ids, kind, key = randomUUID()) => {
    const lines = ids.map((medicineId) => ({ medicineId, unit: 'Pack', quantity: 1 }));
    const amount = lines.reduce((sum, l) => sum + price.get(l.medicineId), 0) / 100;
    const body = { cashSessionId: me.drawer, lines, payments: [{ method: 'Cash', tenderedAmount: amount }], expectedTotal: amount };
    const answer = await me.once(`${url}/sales`, body, key);
    const code = answer.status === 201 ? 'sold' : `${answer.status} ${answer.json?.code}`;
    answers[code] = (answers[code] ?? 0) + 1;
    if (answer.status === 201) { accepted.set(answer.json.id, (accepted.get(answer.json.id) ?? 0) + 1); times[kind].push(answer.ms); } else times.refused.push(answer.ms);
    return { answer, body };
  };
  const { rows: prices } = await db.query('SELECT medicine_id AS id, (pack_price * 100)::int AS cents FROM catalog.medicine_prices');
  const price = new Map(prices.map((p) => [p.id, p.cents]));
  // The first requests compile; they are part of the sales but not of the times.
  await Promise.all(cashiers.map((c, i) => sell(c, [shelf[i].id], 'other')));
  times.other.length = 0;

  const load = cpuLoad();
  // ---------- 1. the last unit
  let wrongRounds = 0;
  for (const id of last) {
    const results = await Promise.all(cashiers.map((c) => sell(c, [id], 'last')));
    const refusals = results.filter((r) => r.answer.status === 409 && r.answer.json.code === 'INVENTORY.INSUFFICIENT_STOCK').length;
    if (refusals !== CASHIERS - 1) wrongRounds++;
  }
  check(wrongRounds === 0, `the last unit, ${ROUNDS} rounds of ${CASHIERS} simultaneous sales: ${ROUNDS - wrongRounds} times exactly one sale and ${CASHIERS - 1} refusals for missing stock`);

  // ---------- 2. hot items
  const sampler = sampleCounterLock();
  const end = Date.now() + SECONDS * 1000;
  let [twice, sameAnswer] = [0, 0];
  await Promise.all(cashiers.map(async (me) => {
    while (Date.now() < end) {
      if (PAUSE > 0) await sleep(dice() * 2000 * PAUSE);
      const wantsHot = dice() < 0.3;
      const ids = new Set();
      while (ids.size < 1 + Math.floor(dice() * 4)) { const m = shelf[Math.floor(dice() * shelf.length)]; if (m.packs > 0) { m.packs--; ids.add(m.id); } }
      if (wantsHot) for (let i = 0; i < 2; i++) ids.add(hot[Math.floor(dice() * hot.length)]);
      const cart = [...ids].map((id) => [dice(), id]).sort((a, b) => a[0] - b[0]).map(([, id]) => id);
      if (dice() < 0.01) { // the network failed and the POS sends the sale again, here even at the same moment
        const key = randomUUID();
        const both = await Promise.all([sell(me, cart, wantsHot ? 'hot' : 'other', key), sell(me, cart, wantsHot ? 'hot' : 'other', key)]);
        if (both.some((b) => b.answer.status === 201)) { twice++; if (both.every((b) => b.answer.status === 201 && b.answer.text === both[0].answer.text)) sameAnswer++; }
      } else await sell(me, cart, wantsHot ? 'hot' : 'other');
    }
  }));
  const counter = await sampler.stop();
  cpu = load();

  // ---------- what the plan demands
  const { rows: [sold] } = await db.query(`SELECT COALESCE(-sum(m.quantity_delta) FILTER (WHERE m.type = 'Sale'), 0)::int AS sold, (SELECT sum(on_hand)::int FROM inventory.batch_balances WHERE medicine_id = ANY($1)) AS rest, count(*) FILTER (WHERE m.balance_after < 0)::int AS negative
    FROM inventory.stock_movements m WHERE m.medicine_id = ANY($1)`, [hot]);
  check(sold.sold + sold.rest === 10 * HOT_UNITS && sold.negative === 0, `hot items: ${sold.sold} units sold and ${sold.rest} left of ${10 * HOT_UNITS}, never below zero`);
  const stored = await scalar(db, 'SELECT count(*) FROM sales.sales') - salesBefore;
  check(stored === accepted.size, `no lost and no extra sale: ${accepted.size} different sales were confirmed and ${stored} are stored`);
  const known = await scalar(db, 'SELECT count(*) FROM sales.sales WHERE id = ANY($1)', [[...accepted.keys()]]);
  check(known === accepted.size, 'every confirmed sale is stored');
  check(sameAnswer === twice, `${twice} sales were sent twice with one key: ${sameAnswer} times one sale and the same answer`);
  const locked = await deadlocks() - deadlocksBefore;
  const attempts = Object.values(answers).reduce((a, b) => a + b, 0);
  const errors = Object.entries(answers).filter(([k]) => k !== 'sold' && k !== '409 INVENTORY.INSUFFICIENT_STOCK');
  const timeouts = answers['503 COMMON.LOCK_TIMEOUT'] ?? 0;
  check(errors.every(([k]) => k === '503 COMMON.LOCK_TIMEOUT'), `answers: ${Object.entries(answers).map(([k, v]) => `${v} × ${k}`).join(', ')}`);
  check(locked <= attempts * 0.001, `deadlocks: ${locked} of ${attempts} sales (at most 0.1%)`);
  check(timeouts <= attempts * 0.005, `lock timeouts: ${timeouts} (at most 0.5%)`);
  const p = (list, n) => (list.length ? Math.round(percentile(list, n)) : '–');
  const rows = [['Hot carts', times.hot, 1500], ['Other carts', times.other, 800], ['Last unit, winner', times.last, 1500], ['Refused: no stock', times.refused, null]];
  for (const [name, list, limit] of rows) if (limit) check(percentile(list, 95) <= limit, `${name}: p95 ${p(list, 95)} ms (at most ${limit})`);
  check(percentile(times.other, 99) <= 1500, `Other carts: p99 ${p(times.other, 99)} ms (at most 1500)`);
  if (counter.held.length) check(percentile(counter.held, 95) <= 20, `the invoice counter is held for p95 ${percentile(counter.held, 95).toFixed(1)} ms (at most 20), estimated from ${counter.held.length} sales that blocked another one; the sampling step was ${counter.step.toFixed(1)} ms`);
  else console.log('       the invoice counter never made another sale wait during the sampling');
  console.log(`\n${table(rows.map(([n, l, limit]) => [n, l.length, limit ?? '–', p(l, 95), p(l, 50), p(l, 99), l.length ? Math.round(Math.max(...l)) : '–']), ['Sales', 'Samples', 'Limit p95 ms', 'p95', 'p50', 'p99', 'Slowest'])}`);
  const long = Object.entries(counter.waits).sort((a, b) => b[1] - a[1]).slice(0, 6);
  if (long.length) console.log(`\nStatements that ran longer than 500 ms, by what they waited for (samples):\n${long.map(([k, v]) => `${v} × ${k}`).join('\n')}`);
  console.log(`\n${CASHIERS} cashiers, ${PAUSE > 0 ? `a pause of ${PAUSE} s on average` : 'no pauses'}: ${((times.hot.length + times.other.length) / SECONDS).toFixed(1)} sales a second; the plan expects ${(CASHIERS / 60).toFixed(2)}.\n`);
}

/**
 * How long one sale holds the counter of the invoice numbers. A sale that waits for it names the sale that holds it; the time
 * between the first and the last sample with the same holder and transaction is the part of its hold in which somebody waited.
 * One step is added, because the hold began and ended between two samples.
 */
function sampleCounterLock() {
  let on = true;
  const seen = new Map();
  const waits = {};
  let samples = 0;
  const begin = performance.now();
  const done = (async () => {
    const db = await connect();
    while (on) {
      const { rows } = await db.query(`SELECT h.pid, h.xact_start::text AS xact FROM pg_stat_activity w, LATERAL unnest(pg_blocking_pids(w.pid)) AS b (pid) JOIN pg_stat_activity h ON h.pid = b.pid
        WHERE w.datname = current_database() AND w.wait_event_type = 'Lock' AND w.query LIKE '%org.document_sequences%' AND (h.wait_event_type IS DISTINCT FROM 'Lock')`);
      const now = performance.now();
      samples++;
      if (samples % 20 === 0) {
        const { rows: long } = await db.query(`SELECT concat_ws(' ', wait_event_type, wait_event, left(regexp_replace(query, '\\s+', ' ', 'g'), 60)) AS what FROM pg_stat_activity WHERE datname = current_database() AND state <> 'idle' AND pid <> pg_backend_pid() AND now() - query_start > interval '500 ms'`);
        for (const { what } of long) waits[what] = (waits[what] ?? 0) + 1;
      }
      for (const r of rows) { const key = `${r.pid} ${r.xact}`; const s = seen.get(key) ?? { first: now, last: now }; s.last = now; seen.set(key, s); }
      await sleep(0);
    }
    await db.end();
  })();
  return { stop: async () => { on = false; await done; const step = (performance.now() - begin) / samples; return { step, waits, held: [...seen.values()].map((s) => s.last - s.first + step) }; } };
}
