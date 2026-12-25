// Shared by the tools of this folder: configuration, database, the Release host, a signed-in HTTP client and statistics.
import { execFileSync, spawn } from 'node:child_process';
import { createHash, generateKeyPairSync, randomUUID } from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import pg from 'pg';

export const here = path.dirname(fileURLToPath(import.meta.url));
export const root = path.resolve(here, '../..');
export const out = path.join(here, '.out');
fs.mkdirSync(out, { recursive: true });

/** Options as `--name value`; a name without a value is true. */
export const args = Object.fromEntries(process.argv.slice(2).map((a, i, all) => (a.startsWith('--') ? [a.slice(2), all[i + 1] && !all[i + 1].startsWith('--') ? all[i + 1] : true] : null)).filter(Boolean));

export const config = {
  pgHost: process.env.PERF_PG_HOST ?? '127.0.0.1',
  pgPort: Number(process.env.PERF_PG_PORT ?? 5436),
  pgUser: process.env.PERF_PG_USER ?? 'pms_owner',
  pgPassword: process.env.PERF_PG_PASSWORD ?? 'pms_dev_password', // the local database of tools/db-local
  database: args.db ?? 'perf_mvp',
  port: Number(process.env.PERF_API_PORT ?? 5481),
};
if (!/^perf_[a-z0-9_]+$/.test(config.database)) throw new Error('These tools only use databases whose name starts with perf_.');

/** Password of every generated user. It exists only in the databases that these tools create. */
export const PASSWORD = 'Perf-Nile-Load-2026';
export const email = (name) => `${name}@perf.example`;
export const BRANCH_CODE = 'PRF01';
export const LOAD_USERS = 20;

// Dates and numerics stay text, so that no value changes on its way through JavaScript.
pg.types.setTypeParser(1082, (v) => v);
pg.types.setTypeParser(20, Number);

export async function connect(database = config.database) {
  const client = new pg.Client({ host: config.pgHost, port: config.pgPort, user: config.pgUser, password: config.pgPassword, database });
  await client.connect();
  return client;
}

export async function withDb(work, database = config.database) {
  const db = await connect(database);
  try { return await work(db); } finally { await db.end(); }
}

export const scalar = async (db, sql, values) => { const { rows } = await db.query(sql, values); return rows.length ? Object.values(rows[0])[0] : undefined; };

export async function recreateDatabase(name) {
  await withDb(async (db) => {
    await db.query(`DROP DATABASE IF EXISTS ${name} WITH (FORCE)`);
    await db.query(`CREATE DATABASE ${name} ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' TEMPLATE template0`);
  }, 'postgres');
}

// ---------------------------------------------------------------- host

const hostDll = path.join(root, 'src/Host/Pharmacy.Host/bin/Release/net10.0/Pharmacy.Host.dll');

function hostEnv(database) {
  const { privateKey } = generateKeyPairSync('ec', { namedCurve: 'P-256', privateKeyEncoding: { type: 'pkcs8', format: 'pem' }, publicKeyEncoding: { type: 'spki', format: 'pem' } });
  return {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Production',
    ConnectionStrings__Default: `Host=${config.pgHost};Port=${config.pgPort};Username=${config.pgUser};Password=${config.pgPassword};Database=${database}`,
    Auth__SigningKeyPem: privateKey, // new for every start, never stored
    App__PublicUrl: `http://127.0.0.1:${config.port}`,
    Files__RootPath: path.join(out, 'files'),
    // One virtual user sends in a minute what a real one sends in an hour.
    // As scripts/server/install.ps1 configures it: without this every request writes six log lines.
    'Serilog__MinimumLevel__Override__Microsoft.AspNetCore': 'Warning',
    RateLimits__RequestsPerUserPerMinute: '1000000',
  };
}

export function buildHost() {
  execFileSync('dotnet', ['build', path.join(root, 'src/Host/Pharmacy.Host'), '-c', 'Release', '--nologo', '-v', 'q'], { stdio: 'inherit' });
}

export function runHost(database, ...command) {
  execFileSync('dotnet', [hostDll, ...command], { cwd: path.dirname(hostDll), env: hostEnv(database), stdio: ['ignore', 'pipe', 'inherit'] });
}

/** Starts the Release host and waits until it answers and its first round of background jobs is done. */
export async function startHost(database = config.database) {
  const url = `http://127.0.0.1:${config.port}`;
  if (await fetch(`${url}/health/live`).then(() => true, () => false)) throw new Error(`Port ${config.port} is already in use.`);
  const started = new Date();
  const log = fs.openSync(path.join(out, 'host.log'), 'w');
  const child = spawn('dotnet', [hostDll, '--urls', url], { cwd: path.dirname(hostDll), env: hostEnv(database), stdio: ['ignore', log, log], windowsHide: true });
  const stop = () => new Promise((resolve) => { if (child.exitCode !== null) resolve(); else { child.once('exit', resolve); child.kill(); } });
  process.once('exit', () => child.kill());
  try {
    await until(async () => {
      if (child.exitCode !== null) throw new Error(`The host stopped. See ${path.join(out, 'host.log')}`);
      return fetch(`${url}/health/live`).then((r) => r.ok, () => false);
    }, 60_000, 'the host');
    // The jobs run one after the other. Those with a short interval run at every start; when they are done and the database
    // is quiet for two seconds, the long ones are done too.
    let quiet = 0;
    await withDb((db) => until(async () => {
      const done = await scalar(db, "SELECT count(*) FROM platform.job_runs WHERE last_finished_at >= $1 AND name IN (SELECT name FROM platform.job_runs ORDER BY last_finished_at DESC LIMIT 3)", [started]);
      const active = await scalar(db, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND state <> 'idle'");
      quiet = done === 3 && active === 0 ? quiet + 1 : 0;
      return quiet >= 8;
    }, 180_000, 'the background jobs'), database);
  } catch (e) { await stop(); throw e; }
  return { stop, log: path.join(out, 'host.log') };
}

export async function until(check, timeout, what) {
  const end = Date.now() + timeout;
  while (!(await check())) {
    if (Date.now() > end) throw new Error(`Waited too long for ${what}.`);
    await sleep(250);
  }
}

export const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// ---------------------------------------------------------------- HTTP

const agent = new http.Agent({ keepAlive: true, maxSockets: 256 });

/** One request; `ms` is what the caller waited: server time, loopback and reading the body. */
export function send({ base = `http://127.0.0.1:${config.port}`, method = 'GET', url, body, headers = {} }) {
  return new Promise((resolve, reject) => {
    const target = new URL(base + url);
    const raw = body === undefined ? undefined : Buffer.isBuffer(body) ? body : Buffer.from(JSON.stringify(body));
    const all = { 'X-Requested-With': 'XMLHttpRequest', ...(raw ? { 'Content-Type': 'application/json', 'Content-Length': raw.length } : {}), ...headers };
    const begin = performance.now();
    const request = http.request({ host: target.hostname, port: target.port, path: target.pathname + target.search, method, headers: all, agent }, (response) => {
      const parts = [];
      response.on('data', (p) => parts.push(p));
      response.on('error', reject);
      response.on('end', () => {
        const ms = performance.now() - begin;
        const text = Buffer.concat(parts).toString('utf8');
        const json = /json/.test(response.headers['content-type'] ?? '') && text ? JSON.parse(text) : undefined;
        resolve({ status: response.statusCode, json, text, ms, etag: response.headers.etag, headers: response.headers });
      });
    });
    request.on('error', reject);
    request.end(raw);
  });
}

/** A signed-in user. `call` fails for an unexpected status, because a refused request is no measurement. */
export async function signIn(address, password = PASSWORD, base = undefined) {
  const login = await send({ base, method: 'POST', url: '/api/v1/auth/login', body: { email: address, password } });
  if (login.status !== 200) throw new Error(`Sign-in of ${address}: ${login.status} ${login.text}`);
  const me = { address, token: login.json.accessToken };
  me.raw = (method, url, body, headers = {}) => send({ base, method, url, body, headers: { Authorization: `Bearer ${me.token}`, ...headers } });
  me.call = async (method, url, body, headers) => {
    const answer = await me.raw(method, url, body, headers);
    if (answer.status >= 300) throw new Error(`${method} ${url} as ${address}: ${answer.status} ${answer.text.slice(0, 500)}`);
    return answer;
  };
  me.get = (url) => me.call('GET', url);
  me.post = (url, body, headers) => me.call('POST', url, body, headers);
  me.once = (url, body, key = randomUUID()) => me.raw('POST', url, body, { 'Idempotency-Key': key });
  return me;
}

/** The user's open drawer, or a new one. */
export async function openDrawer(user, branchUrl) {
  const current = await user.raw('GET', `${branchUrl}/cash-sessions/current`);
  if (current.status === 200) return current.json.id;
  const opened = await user.once(`${branchUrl}/cash-sessions`, { openingFloat: 500 });
  if (opened.status !== 201) throw new Error(`Cash session of ${user.address}: ${opened.text}`);
  return opened.json.id;
}

/** Uploads a file as the form field `file`. */
export function upload(user, url, content, name = 'stock.csv') {
  const boundary = `perf${randomUUID()}`;
  const body = Buffer.concat([
    Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="file"; filename="${name}"\r\nContent-Type: text/csv\r\n\r\n`),
    Buffer.from(content), Buffer.from(`\r\n--${boundary}--\r\n`),
  ]);
  return user.raw('POST', url, body, { 'Content-Type': `multipart/form-data; boundary=${boundary}` });
}

// ---------------------------------------------------------------- numbers

/** Nearest rank: the smallest value that is not below `p` percent of the values. */
export function percentile(values, p) {
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.max(0, Math.ceil(sorted.length * p / 100) - 1)];
}

/** Repeatable random numbers (mulberry32). */
export function random(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** Measures the load of the whole computer from now until the returned function is called, in percent. */
export function cpuLoad() {
  const read = () => os.cpus().reduce((sum, c) => { const t = c.times; return { idle: sum.idle + t.idle, all: sum.all + t.user + t.nice + t.sys + t.idle + t.irq }; }, { idle: 0, all: 0 });
  const before = read();
  return () => { const after = read(); return Math.round(100 * (1 - (after.idle - before.idle) / Math.max(1, after.all - before.all))); };
}

/** The load that other programs cause now, measured for a few seconds. */
export async function loadBefore(seconds = 4) { const stop = cpuLoad(); await sleep(seconds * 1000); return stop(); }

/** Says whether other programs disturbed a measurement: their load before it and, with the host stopped, after it. */
export async function loadReport(before, during) {
  const after = await loadBefore();
  return `CPU load: other programs ${before}% before and ${after}% after the run, everything together ${during}% during it.${Math.max(before, after) > 25 ? ' The computer was busy: repeat the measurement when nothing else runs.' : ''}`;
}

export function table(rows, columns) {
  const cells = [columns, ...rows].map((r) => r.map((c) => (c === undefined || c === null ? '' : String(c))));
  const widths = columns.map((_, i) => Math.max(...cells.map((r) => r[i].length)));
  const line = (r) => `| ${r.map((c, i) => c.padEnd(widths[i])).join(' | ')} |`;
  return [line(cells[0]), `|${widths.map((w) => '-'.repeat(w + 2)).join('|')}|`, ...cells.slice(1).map(line)].join('\n');
}

export const machine = () => `${os.cpus()[0].model.trim()}, ${os.cpus().length} logical processors, ${Math.round(os.totalmem() / 2 ** 30)} GB, ${os.version()} ${os.release()}, Node ${process.version}`;

export const sha = (text) => createHash('sha256').update(text).digest('hex');

export async function scope(db) {
  const { rows } = await db.query(`SELECT o.id AS org, b.id AS branch, b.code, (now() AT TIME ZONE b.time_zone)::date AS today FROM org.organizations o JOIN org.branches b ON b.organization_id = o.id ORDER BY b.created_at LIMIT 1`);
  return { ...rows[0], url: `/api/v1/branches/${rows[0].branch}` };
}
