// Compares two databases row by row: number of rows and a digest over the complete content of every table, read with a program
// that has nothing to do with the backup scripts. Prints a Markdown table; exit code 1 when anything differs.
//   node compare-databases.mjs <postgres://user:password@host:port> <database A> <database B> [name of the backup that B was restored from]
import { createRequire } from 'node:module';

const pg = createRequire(new URL('../../../tools/db-local/db.mjs', import.meta.url))('pg');
const [url, a1, b1, backup = null] = process.argv.slice(2);
const databases = [a1, b1];

async function read(database) {
  const client = new pg.Client(`${url}/${database}`);
  await client.connect();
  await client.query("SET TIME ZONE 'UTC'");
  const { rows: tables } = await client.query("SELECT format('%I.%I', schemaname, tablename) AS name FROM pg_tables WHERE schemaname <> 'information_schema' AND schemaname NOT LIKE 'pg\\_%' ORDER BY 1");
  const result = new Map();
  for (const { name } of tables) {
    // backup.ps1 writes the result of a backup when it is complete, so no backup contains its own row.
    const own = backup && name === 'platform.backup_runs' ? ' WHERE label IS DISTINCT FROM $1' : '';
    const { rows: [row] } = await client.query(`SELECT count(*) AS n, md5(string_agg(d, '' ORDER BY d)) AS digest FROM (SELECT md5(t::text) AS d FROM ${name} t${own}) x`, own ? [backup] : []);
    result.set(name, [row.n, row.digest ?? '-']);
  }
  const { rows: [objects] } = await client.query(`SELECT (SELECT count(*) FROM pg_constraint) AS "constraints", (SELECT count(*) FROM pg_indexes WHERE schemaname NOT LIKE 'pg\\_%') AS indexes, (SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal) AS triggers`);
  for (const [kind, n] of Object.entries(objects)) result.set(`(${kind})`, [n, '-']);
  await client.end();
  return result;
}

const [a, b] = await Promise.all(databases.map(read));
let different = 0;
console.log('| Table | Rows, original | Rows, restored | Content |\n|---|---|---|---|');
for (const name of new Set([...a.keys(), ...b.keys()])) {
  const [x, y] = [a.get(name) ?? ['missing', ''], b.get(name) ?? ['missing', '']];
  const equal = x[0] === y[0] && x[1] === y[1];
  if (!equal) different++;
  console.log(`| ${name} | ${x[0]} | ${y[0]} | ${equal ? 'equal' : 'DIFFERENT'} |`);
}
process.exitCode = different ? 1 : 0; // not exit(): it would cut the output
