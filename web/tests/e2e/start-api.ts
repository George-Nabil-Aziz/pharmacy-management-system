import { spawn, spawnSync } from 'node:child_process';
import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import pg from 'pg';
import { API_URL, CONNECTION_STRING, DATABASE, OWNER, postgres, WEB_URL } from './environment.ts';

// Creates the database again, sets the pharmacy up with the command of the deployment (US-02-04-AC8) and runs the API.
const project = path.resolve(import.meta.dirname, '../../../src/Host/Pharmacy.Host');
const files = mkdtempSync(path.join(tmpdir(), 'pharmacy-e2e-'));
const definition = path.join(files, 'pharmacy.json');
writeFileSync(
  definition,
  JSON.stringify({
    organization: { name: 'صيدلية النور', legalName: null },
    branch: { code: 'CAI01', name: 'الفرع الرئيسي', timeZone: 'Africa/Cairo' },
    owner: { email: OWNER.email, fullName: 'Omar Owner', temporaryPassword: OWNER.temporaryPassword },
  }),
);

const client = new pg.Client(postgres('postgres'));
await client.connect();
await client.query(`DROP DATABASE IF EXISTS ${DATABASE} WITH (FORCE)`);
await client.query(`CREATE DATABASE ${DATABASE}`);
await client.query(`ALTER DATABASE ${DATABASE} SET max_parallel_workers_per_gather = 0`); // as install.ps1 does
await client.end();

const env = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: 'Development',
  ASPNETCORE_URLS: API_URL,
  ConnectionStrings__Default: CONNECTION_STRING,
  App__PublicUrl: WEB_URL,
  RateLimits__RequestsPerUserPerMinute: '3000', // the owner prepares the data of every journey
  RateLimits__FilesPerUserPerHour: '1000', // the same owner imports in several journeys
  RateLimits__MedicineFilesPerUserPerHour: '1000',
  Files__RootPath: path.join(files, 'files'),
};
const run = (...args: string[]) => {
  if (spawnSync('dotnet', args, { cwd: project, env, stdio: 'inherit' }).status !== 0) process.exit(1);
};
if (!process.env.PHARMACY_E2E_BUILT) run('build', '--nologo', '-v', 'q');
const host = path.join(project, 'bin/Debug/net10.0/Pharmacy.Host.dll');
run(host, 'provision', definition);
const api = spawn('dotnet', [host], { cwd: project, env, stdio: 'inherit' });
api.on('exit', (code) => process.exit(code ?? 1));
