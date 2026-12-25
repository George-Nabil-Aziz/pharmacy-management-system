// Imports the opening balances of a branch from CSV files and compares the stock with the physical count, through the API.
// How to use it: docs/operations/OPENING-BALANCE-IMPORT.md. It needs only Node.js, no packages.
//   node opening-balance.mjs import --file typed.csv [--skip-refused] [--post]
//   node opening-balance.mjs reconcile --file counted.csv
//   node opening-balance.mjs lock --yes
// The address and the user come from the environment: PMS_URL, PMS_EMAIL, PMS_PASSWORD.
import { createHash, randomUUID } from 'node:crypto';
import fs from 'node:fs';
import { pathToFileURL } from 'node:url';

export const MAX_ROWS = 5000; // of one file and one document
export const GOAL = 99.5; // percent of matching lines (R-10, RELEASE-PLAN §7)

// ---------------------------------------------------------------- CSV

/** Rows of cells; comma or semicolon, quotes, any line end, with or without a byte order mark. */
export function parseCsv(text) {
  text = text.replace(/^\uFEFF/, '');
  const separator = (text.split(/\r?\n/, 1)[0].match(/;/g) ?? []).length > (text.split(/\r?\n/, 1)[0].match(/,/g) ?? []).length ? ';' : ',';
  const rows = [];
  let [row, cell, quoted] = [[], '', false];
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) { if (c !== '"') cell += c; else if (text[i + 1] === '"') { cell += '"'; i++; } else quoted = false; }
    else if (c === '"' && cell === '') quoted = true;
    else if (c === separator) { row.push(cell); cell = ''; }
    else if (c === '\n' || c === '\r') { if (c === '\r' && text[i + 1] === '\n') i++; row.push(cell); rows.push(row); [row, cell] = [[], '']; }
    else cell += c;
  }
  if (cell !== '' || row.length) { row.push(cell); rows.push(row); }
  return rows.filter((r) => r.some((c) => c.trim() !== ''));
}

const quote = (v) => (/[",;\r\n]/.test(String(v ?? '')) ? `"${String(v).replace(/"/g, '""')}"` : String(v ?? ''));
export const toCsv = (rows) => `\uFEFF${rows.map((r) => r.map(quote).join(',')).join('\r\n')}\r\n`;

/** The table of a file: header names as they are and the data rows. */
export function readTable(text) {
  const [header, ...rows] = parseCsv(text);
  if (!header) throw new Error('The file is empty.');
  const names = header.map((h) => h.trim());
  const at = (name) => names.findIndex((n) => n.toLowerCase() === name.toLowerCase());
  return { header: names, rows, get: (row, name) => (at(name) < 0 ? '' : (row[at(name)] ?? '').trim()) };
}

// The same reading as the server (BatchFormat): Latin digits, upper case, a month means its last day.
const latin = (v) => v.replace(/[٠-٩]/g, (d) => String(d.charCodeAt(0) - 0x660)).replace(/[۰-۹]/g, (d) => String(d.charCodeAt(0) - 0x6f0));
export const batchNumber = (v) => latin(v).trim().toUpperCase();
export function expiryDate(v) {
  const text = latin(v).trim();
  const month = /^(\d{1,2})\/(\d{4})$/.exec(text);
  if (month && +month[1] >= 1 && +month[1] <= 12) return new Date(Date.UTC(+month[2], +month[1], 0)).toISOString().slice(0, 10);
  return /^\d{4}-\d{2}-\d{2}$/.test(text) && !Number.isNaN(Date.parse(text)) && new Date(text).toISOString().slice(0, 10) === text ? text : null;
}

// ---------------------------------------------------------------- API

export async function connectApi({ url, email, password, branchCode }) {
  let token;
  const call = async (method, path, body, headers = {}) => {
    const form = body instanceof FormData;
    const response = await fetch(url + path, { method, headers: { 'X-Requested-With': 'XMLHttpRequest', ...(token ? { Authorization: `Bearer ${token}` } : {}), ...(body && !form ? { 'Content-Type': 'application/json' } : {}), ...headers }, body: form ? body : body && JSON.stringify(body) });
    const text = await response.text();
    if (response.status === 429) { await new Promise((r) => setTimeout(r, 1000 * Number(response.headers.get('retry-after') ?? 5))); return call(method, path, body, headers); }
    return { status: response.status, json: text && /json/.test(response.headers.get('content-type') ?? '') ? JSON.parse(text) : undefined, text, etag: response.headers.get('etag') };
  };
  const ok = (answer, what) => { if (answer.status >= 300) throw new Error(`${what}: ${answer.status} ${answer.json?.code ?? ''} ${answer.json?.title ?? answer.text.slice(0, 300)}`); return answer; };
  const signIn = async () => { token = undefined; token = ok(await call('POST', '/api/v1/auth/login', { email, password }), 'Sign-in').json.accessToken; };
  await signIn();
  const branches = ok(await call('GET', '/api/v1/me/branches'), 'Branches').json;
  const list = branches.items ?? branches;
  const branch = branchCode ? list.find((b) => b.code === branchCode) : list[0];
  if (!branch || (!branchCode && list.length > 1)) throw new Error(`Choose the branch with PMS_BRANCH: ${list.map((b) => b.code).join(', ')}`);
  return { call, ok, signIn, branch, base: `/api/v1/branches/${branch.id}` };
}

async function* pages(api, path) {
  for (let page = 1, seen = 0; ; page++) {
    const { json } = api.ok(await api.call('GET', `${path}${path.includes('?') ? '&' : '?'}pageSize=100&page=${page}`), path);
    yield* json.items;
    seen += json.items.length;
    if (json.items.length === 0 || seen >= json.totalCount) return;
  }
}

/** Uploads one file; the answer is a draft or the list of wrong rows. */
export async function uploadFile(api, header, rows, name = 'opening-balance.csv') {
  const form = new FormData();
  form.append('file', new Blob([toCsv([header, ...rows])], { type: 'text/csv' }), name);
  const answer = await api.call('POST', `${api.base}/inventory/opening-balances/import`, form);
  if (answer.status === 201) return { draft: answer.json.document, rowsRead: answer.json.rowsRead, merged: answer.json.merged, errors: [] };
  if (answer.status === 422 && answer.json.rowErrors) return { errors: answer.json.rowErrors, total: answer.json.totalErrorCount };
  throw new Error(`Import: ${answer.status} ${answer.json?.code} ${answer.json?.reason ?? ''}`);
}

/**
 * Sends the rows in parts of at most 5,000. The server refuses a whole part when one row is wrong; with `skipRefused` the wrong
 * rows are taken out and the rest is sent again. A second round can find more: contradictions between rows are only looked for
 * when every row is readable. Rows with the same batch number stay in one part, because the server compares and merges the rows
 * of one file only.
 */
export async function importRows(api, table, { skipRefused = false } = {}) {
  const result = { drafts: [], refused: [], rows: table.rows.length, merged: 0, slowest: 0 };
  for (let part of split(table)) {
    for (;;) {
      const begin = Date.now();
      const sent = await uploadFile(api, table.header, part.map((p) => p.row));
      result.slowest = Math.max(result.slowest, Date.now() - begin);
      if (sent.draft) { result.drafts.push(sent.draft); result.merged += sent.merged; break; }
      const wrong = new Map();
      for (const e of sent.errors) wrong.set(e.row - 2, [...(wrong.get(e.row - 2) ?? []), `${e.column}: ${e.code}`]);
      for (const [i, reasons] of wrong) result.refused.push({ ...part[i], reasons });
      if (!skipRefused) break;
      part = part.filter((_, i) => !wrong.has(i));
      if (part.length === 0) break;
    }
  }
  return result;
}

function split(table) {
  const key = (l) => batchNumber(table.get(l.row, 'batchNumber'));
  const lines = table.rows.map((row, i) => ({ row, line: i + 2 })); // the line in the spreadsheet
  if (lines.length <= MAX_ROWS) return [lines];
  const sorted = lines.map((l) => [key(l), l]).sort((a, b) => (a[0] < b[0] ? -1 : a[0] > b[0] ? 1 : a[1].line - b[1].line));
  const parts = [];
  for (let from = 0; from < sorted.length;) {
    let to = Math.min(from + MAX_ROWS, sorted.length);
    while (to < sorted.length && to > from + 1 && sorted[to][0] === sorted[to - 1][0]) to--;
    if (to === from + 1 && sorted.length > to) to = Math.min(from + MAX_ROWS, sorted.length); // more than 5,000 rows of one number
    parts.push(sorted.slice(from, to).map(([, l]) => l));
    from = to;
  }
  return parts;
}

export async function postDraft(api, id) {
  return api.ok(await api.call('POST', `${api.base}/inventory/opening-balances/${id}/post`, undefined, { 'Idempotency-Key': randomUUID() }), 'Posting').json;
}

/** Every batch with stock. Batches of one number and expiry date with different costs are one line on the shelf, so they are added up. */
export async function readStock(api) {
  const stock = new Map();
  for await (const b of pages(api, `${api.base}/inventory/batches?onlyWithStock=true`)) {
    const key = `${b.medicine.code}|${b.batchNumber}|${b.expiryDate}`;
    const line = stock.get(key) ?? { code: b.medicine.code, name: b.medicine.tradeNameEn, batch: b.batchNumber, expiry: b.expiryDate, quantity: 0, value: 0, ids: [] };
    line.quantity += b.onHand;
    line.value += Math.round((b.onHandValue ?? 0) * 100);
    line.ids.push({ id: b.id, onHand: b.onHand, medicineId: b.medicine.id });
    stock.set(key, line);
  }
  return stock;
}

/** Reads the counted lines. The medicine can be a code or its primary barcode, the unit `base` or `pack`, like in the import file. */
export async function readCount(api, table) {
  const medicines = new Map();
  for await (const m of pages(api, '/api/v1/catalog/medicines')) { medicines.set(m.code.toUpperCase(), m); if (m.primaryBarcode) medicines.set(m.primaryBarcode.toUpperCase(), m); }
  const counted = new Map();
  table.rows.forEach((row, i) => {
    const text = latin(table.get(row, 'medicineCode')).toUpperCase();
    const medicine = medicines.get(text);
    const [batch, expiry] = [batchNumber(table.get(row, 'batchNumber')), expiryDate(table.get(row, 'expiry'))];
    const quantity = Number(latin(table.get(row, 'quantity'))) * (table.get(row, 'unit').toLowerCase() === 'pack' ? medicine?.packSize ?? 1 : 1);
    if (!expiry || !Number.isInteger(quantity) || quantity < 0) throw new Error(`Line ${i + 2} of the count is not readable. Correct the count first: it is the truth that the system is compared with.`);
    const key = `${medicine?.code ?? text}|${batch}|${expiry}`;
    const line = counted.get(key) ?? { code: medicine?.code ?? text, batch, expiry, quantity: 0 };
    line.quantity += quantity;
    counted.set(key, line);
  });
  return counted;
}

/**
 * The reconciliation figure. A line is one medicine, batch number and expiry date. It matches when the system has exactly the
 * counted quantity. The denominator is every counted line plus every line that only the system has, so stock that nobody
 * counted lowers the figure too. Nothing is rounded up: 99.499% is below the goal.
 */
export function compare(counted, stock) {
  const differences = [];
  let matched = 0;
  for (const [key, c] of counted) {
    const s = stock.get(key);
    if (c.quantity === 0 && !s) continue;
    if (s?.quantity === c.quantity) { matched++; continue; }
    differences.push({ kind: s ? 'quantity' : 'missing', ...c, counted: c.quantity, system: s?.quantity ?? 0 });
  }
  const onlySystem = [...stock].filter(([key]) => !counted.has(key)).map(([, s]) => ({ kind: 'only in the system', ...s, counted: 0, system: s.quantity }));
  differences.push(...onlySystem);
  const lines = matched + differences.length;
  const percent = lines === 0 ? 0 : (matched * 100) / lines;
  const count = (kind) => differences.filter((d) => d.kind === kind).length;
  return { lines, matched, percent, reached: percent >= GOAL, missing: count('missing'), wrongQuantity: count('quantity'), onlySystem: onlySystem.length, differences };
}

export const figure = (r) => `${(Math.floor(r.percent * 1000) / 1000).toFixed(3)}% (${r.matched} of ${r.lines} lines match; ${r.missing} missing in the system, ${r.wrongQuantity} with another quantity, ${r.onlySystem} only in the system)`;

// ---------------------------------------------------------------- command line

async function main() {
  const [command, ...rest] = process.argv.slice(2);
  const options = Object.fromEntries(rest.map((a, i) => (a.startsWith('--') ? [a.slice(2), rest[i + 1]?.startsWith('--') === false ? rest[i + 1] : true] : null)).filter(Boolean));
  const file = () => { if (typeof options.file !== 'string') throw new Error('--file is missing.'); return fs.readFileSync(options.file, 'utf8'); };
  if (!['import', 'reconcile', 'lock'].includes(command)) throw new Error('Use import, reconcile or lock. See docs/operations/OPENING-BALANCE-IMPORT.md.');
  const { PMS_URL: url, PMS_EMAIL: email, PMS_PASSWORD: password, PMS_BRANCH: branchCode } = process.env;
  if (!url || !email || !password) throw new Error('Set PMS_URL, PMS_EMAIL and PMS_PASSWORD first.');
  const api = await connectApi({ url: url.replace(/\/$/, ''), email, password, branchCode });

  if (command === 'import') {
    const text = file();
    // The server adds a second import of the same file to the stock. This note beside the file prevents it.
    const hash = createHash('sha256').update(text).digest('hex');
    const note = `${options.file}.posted.json`;
    if (fs.existsSync(note) && JSON.parse(fs.readFileSync(note, 'utf8')).sha256 === hash) throw new Error(`This file was already posted, or its posting was interrupted (${note}). Posting it again would double the stock. The documents in the note show what is stock and what is still a draft: post the remaining drafts one by one.`);
    const table = readTable(text);
    const result = await importRows(api, table, { skipRefused: options['skip-refused'] === true });
    if (result.refused.length) {
      const refused = `${options.file}.refused.csv`;
      fs.writeFileSync(refused, toCsv([[...table.header, 'line', 'reasons'], ...result.refused.sort((a, b) => a.line - b.line).map((r) => [...table.header.map((_, i) => r.row[i] ?? ''), r.line, r.reasons.join('; ')])]));
      console.log(`${result.refused.length} of ${result.rows} lines are wrong. They are in ${refused} with the reasons.${options['skip-refused'] ? ' Correct them, remove the last two columns and import that file too.' : ' Nothing was posted: correct them and import the file again, or use --skip-refused to import the others first.'}`);
      if (!options['skip-refused']) { process.exitCode = 1; return; }
    }
    if (result.merged) console.log(`CHECK: ${result.merged} lines repeat a medicine, batch, expiry date and cost. Their quantities were added up. Is that right, or was a line typed twice?`);
    // Written before the first posting: a file of several parts that fails halfway must not be sent again as a whole.
    const documents = result.drafts.map((d) => ({ id: d.id, posted: false }));
    const remember = () => fs.writeFileSync(note, JSON.stringify({ sha256: hash, postedAt: new Date(), documents }));
    if (options.post && documents.length) remember();
    for (const [i, draft] of result.drafts.entries()) {
      if (!options.post) { console.log(`Draft ${draft.id} with ${draft.lineCount} lines is saved. It is not stock yet: run again with --post.`); continue; }
      const posted = await postDraft(api, draft.id);
      documents[i].posted = true;
      remember();
      console.log(`${posted.number}: ${posted.lineCount} lines posted, value ${posted.value}.`);
    }
  }

  if (command === 'reconcile') {
    const result = compare(await readCount(api, readTable(file())), await readStock(api));
    console.log(`Match: ${figure(result)}. The goal is ${GOAL}%: ${result.reached ? 'reached' : 'NOT reached'}.`);
    if (result.differences.length) {
      const target = `${options.file}.differences.csv`;
      fs.writeFileSync(target, toCsv([['difference', 'medicineCode', 'batchNumber', 'expiry', 'counted', 'system'], ...result.differences.map((d) => [d.kind, d.code, d.batch, d.expiry, d.counted, d.system])]));
      console.log(`The differences are in ${target}.`);
    }
    process.exitCode = result.reached ? 0 : 1;
  }

  if (command === 'lock') {
    if (options.yes !== true) throw new Error('Locking cannot be undone. After it nobody can post an opening balance in this branch. Repeat with --yes.');
    const locked = api.ok(await api.call('POST', `${api.base}/inventory/opening-balances/lock`), 'Lock').json;
    console.log(`Locked at ${locked.lockedAt}.`);
  }
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) await main().catch((e) => { console.error(e.message); process.exitCode = 1; });
