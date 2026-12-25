// Rehearses the opening balance import (T-9.5) with invented data through the real API, on a database of its own.
//   node rehearse-import.mjs [--db perf_import] [--medicines 1500] [--lines 6000] [--build] [--keep]
// "Counted" is what is on the shelves. "Typed" is the file that somebody wrote from it, with mistakes: some that the server can
// see and some that it cannot. Exit code 1 when a step does not do what docs/operations/OPENING-BALANCE-IMPORT.md promises.
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { args, BRANCH_CODE, buildHost, config, email, here, loadBefore, out, PASSWORD, random, recreateDatabase, runHost, signIn, startHost, table, withDb } from './lib.mjs';
import { compare, connectApi, figure, GOAL, importRows, MAX_ROWS, postDraft, readCount, readStock, readTable, toCsv } from './opening-balance.mjs';

const DB = args.db ?? 'perf_import';
const [MEDICINES, LINES] = [Number(args.medicines ?? 1500), Number(args.lines ?? 6000)];
let failed = 0;
const check = (ok, text) => { console.log(`${ok ? 'ok    ' : 'FAILED'} ${text}`); if (!ok) failed++; };

if (args.build) buildHost();
const idle = await loadBefore();
await recreateDatabase(DB);
const definition = path.join(out, 'provision-import.json');
fs.writeFileSync(definition, JSON.stringify({ organization: { name: 'صيدلية التجربة', legalName: 'Rehearsal Pharmacy' }, branch: { code: BRANCH_CODE, name: 'فرع التجربة', timeZone: 'Africa/Cairo' }, owner: { email: email('owner'), fullName: 'Perf Owner', temporaryPassword: PASSWORD } }));
runHost(DB, 'provision', definition);
await withDb(async (db) => {
  await db.query('UPDATE identity.users SET must_change_password = false');
  // A second person: large corrections need an approval by somebody else (BR-04-013).
  await db.query(`WITH u AS (INSERT INTO identity.users (id, organization_id, email, full_name, password_hash, status, must_change_password, security_stamp, created_at, updated_at, all_branches)
    SELECT gen_random_uuid(), organization_id, '${email('manager')}', 'Perf Manager', password_hash, 'Active', false, gen_random_uuid(), now(), now(), true FROM identity.users RETURNING id, organization_id)
    INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT u.organization_id, u.id, r.id FROM u JOIN identity.roles r ON r.organization_id = u.organization_id AND r.system_code = 'MANAGER'`);
}, DB);

const host = await startHost(DB);
try { await rehearse(); } finally { await host.stop(); }
if (!args.keep) await withDb((db) => db.query(`DROP DATABASE IF EXISTS ${DB} WITH (FORCE)`), 'postgres');
console.log(failed ? `\nFAILED: ${failed} steps.` : '\nThe rehearsal succeeded.');
process.exitCode = failed ? 1 : 0;

async function rehearse() {
  const dice = random(95);
  const owner = await signIn(email('owner'));
  const api = await connectApi({ url: `http://127.0.0.1:${config.port}`, email: email('owner'), password: PASSWORD });

  // ---------- the catalog, one request for each medicine: there is no catalog import in the first release
  const category = (await owner.post('/api/v1/catalog/categories', { nameEn: 'Shelf' })).json.id;
  const form = (await owner.get('/api/v1/catalog/dosage-forms?pageSize=100')).json.items.find((f) => f.code === 'TABLET').id;
  const medicines = [];
  let begin = Date.now();
  for (let i = 0; i < MEDICINES; i += 10) {
    medicines.push(...await Promise.all(Array.from({ length: Math.min(10, MEDICINES - i) }, async (_, k) => {
      const [n, packSize] = [i + k, [1, 10, 20, 30][(i + k) % 4]];
      const barcode = `SHELF-${String(n).padStart(5, '0')}`;
      const m = (await owner.post('/api/v1/catalog/medicines', { tradeNameEn: `Rehearsal ${n}`, categoryId: category, dosageFormId: form, packSize, baseUnitNameEn: 'tablet', allowSplitPack: packSize > 1, price: { packPrice: 40 + n % 200 }, barcodes: [{ code: barcode, format: 'Internal' }] })).json;
      return { id: m.id, code: m.code, packSize, barcode };
    })));
  }
  console.log(`       ${medicines.length} medicines created one by one in ${Math.round((Date.now() - begin) / 1000)} s`);
  const inactive = medicines.at(-1);
  await owner.post(`/api/v1/catalog/medicines/${inactive.id}/deactivate`, { reason: 'No longer sold' });

  // ---------- what is on the shelves, and the file that was typed from it
  const header = ['medicineCode', 'batchNumber', 'expiry', 'unitCost', 'quantity', 'unit'];
  const day = (n) => new Date(Date.now() + n * 86_400_000).toISOString().slice(0, 10);
  const counted = Array.from({ length: LINES }, (_, i) => {
    const m = medicines[i % (MEDICINES - 1)];
    const packs = 1 + Math.floor(dice() * 20);
    const month = day(30 + Math.floor(dice() * 900)).slice(0, 7).split('-');
    return { m, row: [i % 3 === 0 ? m.barcode : m.code, `L${String(1000 + i)}`, i % 2 ? `${month[1]}/${month[0]}` : `${month[0]}-${month[1]}-15`, (1 + dice() * 20).toFixed(4), String(i % 4 ? packs : packs * m.packSize), i % 4 ? 'pack' : 'base'] };
  });
  const typed = counted.map((c) => ({ ...c, row: [...c.row], right: c.row, mistake: null }));
  const [CODE, BATCH, EXPIRY, COST, QUANTITY, UNIT] = [0, 1, 2, 3, 4, 5];
  let next = 7; // every planted mistake is on a line of its own
  const plant = (n, mistake, seen, change) => { for (let i = 0; i < n; i++) { const line = typed[next]; line.mistake = mistake; line.seen = seen; change(line.row, line, i); next += 53; } };
  // What the server can see …
  plant(10, 'unknown medicine', true, (r, _, i) => { r[CODE] = `NO-SUCH-${i}`; });
  plant(3, 'medicine that is no longer active', true, (r) => { r[CODE] = inactive.code; });
  plant(8, 'impossible expiry date', true, (r) => { r[EXPIRY] = '2027-02-30'; });
  plant(8, 'zero quantity', true, (r) => { r[QUANTITY] = '0'; });
  plant(4, 'negative quantity', true, (r) => { r[QUANTITY] = '-5'; });
  plant(8, 'decimal comma in the cost', true, (r) => { r[COST] = r[COST].replace('.', ','); });
  plant(4, 'no batch number', true, (r) => { r[BATCH] = ''; });
  plant(2, 'formula in a cell', true, (r) => { r[BATCH] = '=1+1'; });
  // … also a batch that appears twice with different expiry dates: the same medicine and number, so both lines are refused.
  const second = [];
  plant(5, 'one batch with two expiry dates', true, (r, line) => { const other = [...r]; other[EXPIRY] = '01/2031'; other[QUANTITY] = '1'; second.push({ m: line.m, row: other, right: null, mistake: 'one batch with two expiry dates', seen: true }); });
  // What it cannot see: the line is possible, only wrong.
  plant(8, 'quantity with a digit too many', false, (r) => { r[QUANTITY] += '0'; });
  plant(6, 'wrong but possible expiry date', false, (r) => { r[EXPIRY] = '11/2030'; });
  plant(5, 'wrong batch number', false, (r) => { r[BATCH] = r[BATCH].replace('L', 'I'); });
  plant(4, 'the code of another medicine', false, (r, line) => { r[CODE] = medicines[(medicines.indexOf(line.m) + 700) % (MEDICINES - 1)].code; });
  plant(4, 'packs entered as single units', false, (r, line) => { while (line.m.packSize === 1 || r[UNIT] !== 'pack') { line.mistake = null; next += 1; line = typed[next]; line.mistake = 'packs entered as single units'; line.seen = false; r = line.row; } r[UNIT] = 'base'; });
  plant(6, 'line typed twice', false, (r, line) => { second.push({ m: line.m, row: [...r], right: null, mistake: 'line typed twice', seen: false }); });
  plant(6, 'line forgotten', false, (r, line) => { line.forgotten = true; });
  const file = [...typed.filter((t) => !t.forgotten), ...second];
  const visible = file.filter((t) => t.seen);
  const hidden = [...file.filter((t) => t.mistake && t.seen === false), ...typed.filter((t) => t.forgotten)];
  const shelves = readTable(toCsv([header, ...counted.map((c) => c.row)]));
  const asTable = (lines) => readTable(toCsv([header, ...lines.map((l) => l.row)]));
  const count = await readCount(api, shelves);
  check(count.size === LINES, `${LINES} counted lines, ${file.length} typed lines with ${visible.length} mistakes that the server can see and ${hidden.length} that it cannot`);

  const results = [];
  const reconcile = async (step, refused) => { const r = compare(count, await readStock(api)); results.push([step, refused, r.missing + r.wrongQuantity + r.onlySystem, r.matched, r.lines, `${(Math.floor(r.percent * 1000) / 1000).toFixed(3)}%`, r.reached ? 'yes' : 'no']); return r; };

  // ---------- 1. the file as it was typed
  const first = await importRows(api, asTable(file));
  const parts = Math.ceil(file.length / MAX_ROWS);
  check(first.drafts.length < parts && first.refused.length > 0, `the file as typed: ${parts - first.drafts.length} of ${parts} parts are refused because of single lines, and nothing is posted`);
  await reconcile('1. File as typed', file.length);

  // ---------- 2. without the refused lines
  const good = await importRows(api, asTable(file), { skipRefused: true });
  const refusedLines = new Set(good.refused.map((r) => file[r.line - 2]));
  const missedByServer = visible.filter((v) => !refusedLines.has(v));
  const refusedWrongly = [...refusedLines].filter((l) => !l.seen);
  check(missedByServer.length === 0 && refusedWrongly.length === 0, `every one of the ${visible.length} visible mistakes is refused with its line number, and no right line is${missedByServer.length ? `; not seen: ${missedByServer.map((m) => `${m.mistake} ${m.row}`).join(' | ')}` : ''}`);
  for (const reason of [...new Set(visible.map((v) => v.mistake))]) {
    const codes = new Set(good.refused.filter((r) => file[r.line - 2].mistake === reason).flatMap((r) => r.reasons));
    console.log(`       ${reason}: ${[...codes].join(', ')}`);
  }
  check(good.slowest <= 10_000, `the slowest import of a part took ${good.slowest} ms (NFR-04-003: at most 10,000 for 5,000 lines)`);
  check(good.merged === 6, `the ${good.merged} lines typed twice are reported as merged`);
  const posting = [];
  for (const draft of good.drafts) { begin = Date.now(); const posted = await postDraft(api, draft.id); posting.push({ lines: posted.lineCount, ms: Date.now() - begin }); }
  check(Math.max(...posting.map((p) => p.ms)) <= 30_000, `posting: ${posting.map((p) => `${p.lines} lines in ${p.ms} ms`).join(', ')} (PT-07: at most 30,000 for 5,000 lines)`);
  await reconcile('2. Right lines imported', good.refused.length);

  // ---------- 3. the refused lines, corrected
  const corrected = [...refusedLines].filter((l) => l.right);
  const again = await importRows(api, asTable(corrected.map((l) => ({ row: l.right }))));
  check(again.refused.length === 0 && again.drafts.length === 1, `the ${corrected.length} corrected lines are accepted as a second file`);
  await postDraft(api, again.drafts[0].id);
  const before = await reconcile('3. Refused lines corrected', 0);
  check(!before.reached, `without a comparison with the count nobody would know that ${before.differences.length} lines are still wrong (${figure(before)})`);

  // ---------- 4. the differences to the count: a wrong label is reclassified, what is too much goes out with the same adjustment,
  // and what is missing comes in as another opening balance
  const stock = await readStock(api);
  const costOf = new Map(counted.map((c) => [c.row[BATCH], c]));
  const [missing, tooMuch] = [[], []];
  const relabelled = new Set();
  for (const wrong of before.differences.filter((d) => d.kind === 'only in the system')) {
    const right = before.differences.find((d) => d.kind === 'missing' && !relabelled.has(d) && d.code === wrong.code && d.counted === wrong.system && (d.batch === wrong.batch || d.expiry === wrong.expiry));
    if (!right || wrong.ids.length > 1) continue;
    relabelled.add(wrong).add(right);
    tooMuch.push({ batchId: wrong.ids[0].id, newBatch: { batchNumber: right.batch, expiry: right.expiry }, quantity: wrong.system, reasonCode: 'Reclassification', note: 'Typing error in the opening balance' });
  }
  for (const d of before.differences.filter((x) => !relabelled.has(x))) {
    const change = d.counted - d.system;
    if (change > 0) { const c = costOf.get(d.batch); missing.push({ row: [d.code, d.batch, d.expiry, c.row[COST], String(change), 'base'] }); continue; }
    let rest = -change;
    for (const b of stock.get(`${d.code}|${d.batch}|${d.expiry}`).ids) { const take = Math.min(rest, b.onHand); if (take > 0) tooMuch.push({ batchId: b.id, direction: 'Decrease', quantity: take, reasonCode: 'DataEntryError', note: 'Typing error in the opening balance' }); rest -= take; }
  }
  // The decrease comes first, so that no step makes the stock higher than it is.
  const draft = await owner.post(`${api.base}/inventory/adjustments`, { note: 'Differences to the count', lines: tooMuch });
  const submitted = await owner.once(`${api.base}/inventory/adjustments/${draft.json.id}/submit`);
  let state = submitted.json?.status;
  if (state === 'PendingApproval') state = (await (await signIn(email('manager'))).once(`${api.base}/inventory/adjustments/${draft.json.id}/approve`)).json?.status;
  check(state === 'Posted', `one adjustment gives ${relabelled.size / 2} batches their right number or expiry date and takes ${tooMuch.length - relabelled.size / 2} surplus quantities out${submitted.json?.status === 'PendingApproval' ? ', approved by a second person' : ''}`);
  const rest = await importRows(api, asTable(missing), { skipRefused: true });
  for (const d of rest.drafts) await postDraft(api, d.id);
  check(rest.refused.length === 0, `${missing.length} missing quantities are added with a third file${rest.refused.length ? `; refused: ${[...new Set(rest.refused.flatMap((r) => r.reasons))].join(', ')}` : ''}`);
  await reconcile('4. Differences corrected', rest.refused.length);

  const final = compare(count, await readStock(api));
  check(final.reached, `the goal of ${GOAL}% is reached: ${figure(final)}`);
  for (const d of final.differences) console.log(`       still different: ${d.kind} ${d.code} ${d.batch} ${d.expiry} counted ${d.counted}, system ${d.system}`);

  // ---------- 5. accidents
  const one = asTable([{ row: [medicines[0].code, 'TWICE', '05/2031', '1.0000', '7', 'base'] }]);
  for (let i = 0; i < 2; i++) await postDraft(api, (await importRows(api, one)).drafts[0].id);
  const twice = (await readStock(api)).get(`${medicines[0].code}|TWICE|2031-05-31`);
  console.log(`       the same file imported and posted twice: ${twice.quantity} units instead of 7. The server cannot tell it from a second delivery of the same batch; opening-balance.mjs refuses a file that it has posted before.`);
  const source = path.join(out, 'twice.csv');
  fs.rmSync(`${source}.posted.json`, { force: true });
  fs.writeFileSync(source, toCsv([header, [medicines[1].code, 'TWICE', '05/2031', '1.0000', '7', 'base']]));
  const command = (...a) => spawnSync(process.execPath, [path.join(here, 'opening-balance.mjs'), ...a], { encoding: 'utf8', env: { ...process.env, PMS_URL: `http://127.0.0.1:${config.port}`, PMS_EMAIL: email('owner'), PMS_PASSWORD: PASSWORD } });
  const [once, repeated] = [command('import', '--file', source, '--post'), command('import', '--file', source, '--post')];
  check(once.status === 0 && repeated.status === 1 && /already posted/.test(repeated.stderr), `the command line tool posts a file once and refuses it the second time${once.status ? `: ${once.stderr}` : ''}`);

  // ---------- 6. the system agrees with itself
  const run = (await owner.post('/api/v1/inventory/reconciliation-runs')).json;
  check(run.openFindings === 0, `ledger and balances agree for all ${run.batchesChecked} batches`);
  const locked = command('lock', '--yes');
  const after = await api.call('POST', `${api.base}/inventory/opening-balances`, { lines: [] });
  check(locked.status === 0 && after.status !== 201, `after the lock nothing more can be posted (${(await importRows(api, one).catch((e) => e.message))})`);

  console.log(`\n${table(results, ['Step', 'Lines not imported', 'Wrong lines', 'Matching', 'Lines', 'Match', `Goal ${GOAL}%`])}`);
  console.log(`\nCPU load before the start: ${idle}% (other programs).`);
}
