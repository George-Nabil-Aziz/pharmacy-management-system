// Stand-in for psql, pg_dump and pg_restore on a computer without them (tools/db-local has only the server). It exists to test
// the logic of the scripts in scripts/server against a real PostgreSQL. It is NOT a backup tool: the "dump" holds the rows as
// JSON, and "pg_restore" lets the application create the tables. It proves nothing about the real pg_dump and pg_restore.
//
// STANDIN_ADMIN: connection of a superuser as URL (rows are loaded without triggers). STANDIN_HOST: path of Pharmacy.Host.exe.
// STANDIN_FAIL=pg_dump: this tool fails half-way, like on a full disk.
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import readline from 'node:readline';
import zlib from 'node:zlib';

const require = createRequire(new URL('../../../tools/db-local/db.mjs', import.meta.url));
const pg = require('pg');
const [tool, ...args] = process.argv.slice(2);
const option = (name) => args.find((a) => a.startsWith(`${name}=`))?.slice(name.length + 1);
const env = process.env;
const text = { getTypeParser: () => (v) => v };

function stop(message, code = 1) {
  process.stderr.write(`${tool}: error: ${message}\n`);
  process.exit(code);
}

async function connect(config) {
  const client = new pg.Client({ types: text, ...config });
  client.on('error', () => {});
  try { await client.connect(); } catch (e) { stop(`connection to server at "${env.PGHOST}", port ${env.PGPORT} failed: ${e.message || e.code}`, 2); }
  return client;
}
const asUser = (database) => connect({ host: env.PGHOST, port: Number(env.PGPORT), user: env.PGUSER, password: env.PGPASSWORD ?? '', database });

if (tool === 'psql') {
  const client = await asUser(args.includes('-d') ? args[args.indexOf('-d') + 1] : env.PGDATABASE);
  await client.query(`SET TIME ZONE '${env.PGTZ ?? 'UTC'}'`);
  let sql = '';
  for await (const line of readline.createInterface({ input: process.stdin })) {
    if (line.startsWith('\\echo ')) { process.stdout.write(`${line.slice(6)}\n`); continue; }
    sql += `${line}\n`;
    if (!line.trimEnd().endsWith(';')) continue;
    try {
      for (const result of [await client.query({ text: sql, rowMode: 'array' })].flat()) {
        for (const row of result.rows) process.stdout.write(`${row.map((v) => v ?? '').join('|')}\n`);
      }
    } catch (e) { stop(e.message, 3); }
    sql = '';
  }
  await client.end();
} else if (tool === 'pg_dump') {
  const client = await asUser(env.PGDATABASE);
  await client.query('BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY');
  await client.query(`SET TRANSACTION SNAPSHOT '${option('--snapshot')}'`);
  const file = option('--file');
  if (env.STANDIN_FAIL === 'pg_dump') { fs.writeFileSync(file, 'half'); stop('could not write to file: No space left on device'); }
  const tables = (await client.query(`
    SELECT format('%I.%I', n.nspname, c.relname) AS name, string_agg(quote_ident(a.attname), ', ' ORDER BY a.attnum) AS columns
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = ''
    WHERE c.relkind = 'r' AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\\_%' GROUP BY 1 ORDER BY 1`)).rows;
  for (const table of tables) table.rows = (await client.query(`SELECT row_to_json(t)::text AS r FROM (SELECT ${table.columns} FROM ${table.name}) t`)).rows.map((r) => r.r);
  const sequences = (await client.query("SELECT format('%I.%I', schemaname, sequencename) AS name, last_value FROM pg_sequences WHERE last_value IS NOT NULL")).rows;
  fs.writeFileSync(file, zlib.gzipSync(JSON.stringify({ tables, sequences })));
  await client.end();
} else if (tool === 'pg_restore') {
  let content;
  try { content = JSON.parse(zlib.gunzipSync(fs.readFileSync(args.at(-1)))); } catch { stop('input file does not appear to be a valid archive'); }
  if (args.includes('--list')) process.exit(0);
  const database = option('--dbname');
  execFileSync(env.STANDIN_HOST, ['migrate'], {
    stdio: ['ignore', 'ignore', 'inherit'],
    env: { ...env, ASPNETCORE_ENVIRONMENT: 'Testing', ConnectionStrings__Default: `Host=${env.PGHOST};Port=${env.PGPORT};Username=${env.PGUSER};Password=${env.PGPASSWORD};Database=${database}` },
  });
  const url = new URL(env.STANDIN_ADMIN);
  url.pathname = `/${database}`;
  const client = await connect({ connectionString: url.href });
  await client.query('SET session_replication_role = replica');
  await client.query('BEGIN');
  await client.query(`TRUNCATE ${content.tables.map((t) => t.name).join(', ')}`);
  for (const { name, columns, rows } of content.tables) {
    for (let i = 0; i < rows.length; i += 1000) {
      await client.query(`INSERT INTO ${name} (${columns}) OVERRIDING SYSTEM VALUE SELECT ${columns} FROM json_populate_recordset(NULL::${name}, $1)`, [`[${rows.slice(i, i + 1000).join(',')}]`]);
    }
  }
  for (const s of content.sequences) await client.query('SELECT setval($1::regclass, $2::bigint)', [s.name, s.last_value]);
  await client.query('COMMIT');
  await client.end();
} else stop('unknown tool');
