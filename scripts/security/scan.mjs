/**
 * Suite S7 of the security plan without a build server: known vulnerabilities of the packages, and secrets in tracked files.
 *
 *   node scripts/security/scan.mjs
 *
 * Needs the internet (nuget.org and npmjs.org have the lists of vulnerabilities). Ends with 1 when something is found that the
 * plan does not allow: any critical vulnerability, a high one that is not in ACCEPTED, or a secret.
 */
import { execFile } from 'node:child_process';
import { readFileSync, statSync } from 'node:fs';
import { promisify } from 'node:util';

const run = promisify(execFile);
const options = { maxBuffer: 1 << 28, shell: process.platform === 'win32' };
const output = (...args) => run(...args, options).then((r) => r.stdout, (error) => error.stdout || Promise.reject(error)); // npm audit ends with 1 when it finds something

/** High vulnerabilities that somebody looked at: "package": "why it is no risk here, and until when". */
const ACCEPTED = {};

/** Values that are meant to be public: the local database and the invented users of tests and samples. */
const PUBLIC = /P@ssw0rd!|c2lnbmF0dXJlLXZhbHVl|pms_dev_password|pms_owner|Nile-Pharma-2026|Change-Me-2026|Delta-Clinic-77|example\.(eg|com|invalid)|pharmacy\.local/;
const SECRETS = {
  'private key': /-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----\s*\n\s*[A-Za-z0-9+/=]{40}/,
  'cloud key': /\b(?:AKIA|ASIA)[A-Z0-9]{16}\b|\bAIza[A-Za-z0-9_-]{35}\b/,
  'GitHub, npm or Slack token': /\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{40,}|npm_[A-Za-z0-9]{36}|xox[abprs]-[A-Za-z0-9-]{10,})\b/,
  'signed token': /\beyJ[A-Za-z0-9_-]{15,}\.eyJ[A-Za-z0-9_-]{15,}\.[A-Za-z0-9_-]{20,}/,
  'connection string with a password': /Password=(?!\$|\{|<|\*|"|'|;)[^;"'\s]{6,}/i,
  'e-mail address of a person': /[A-Za-z0-9._%+-]+@(?:gmail|hotmail|outlook|yahoo|live|icloud)\.[a-z]+/i,
  'folder of a person': /[A-Z]:[\\/]+Users[\\/]+(?!Public|\$|<|%)[A-Za-z0-9._-]+/,
};

const problems = [];

async function dotnetPackages() {
  const report = JSON.parse((await output('dotnet', ['list', 'package', '--vulnerable', '--include-transitive', '--format', 'json'])).replace(/^[^{]*/, ''));
  let projects = 0;
  for (const project of report.projects ?? []) {
    projects++;
    for (const framework of project.frameworks ?? [])
      for (const p of [...(framework.topLevelPackages ?? []), ...(framework.transitivePackages ?? [])])
        for (const v of p.vulnerabilities ?? []) judge(`NuGet ${p.id} ${p.resolvedVersion}`, p.id, v.severity, v.advisoryurl);
  }
  if (projects === 0) throw new Error('dotnet listed no project');
  return `${projects} .NET projects`;
}

async function npmPackages(folder) {
  const report = JSON.parse(await output('npm', ['audit', '--omit=dev', '--json', '--prefix', folder]));
  if (!report.metadata) throw new Error(`npm audit in ${folder}: ${report.message ?? 'no answer'}`);
  for (const [name, v] of Object.entries(report.vulnerabilities)) judge(`npm ${name} (${folder})`, name, v.severity, v.via.find((x) => x.url)?.url ?? '');
  return `${report.metadata.dependencies.prod} npm packages of ${folder}`;
}

function judge(what, id, severity, url) {
  const level = severity.toLowerCase();
  if (level === 'critical' || (level === 'high' && !(id in ACCEPTED))) problems.push(`${what}: ${severity} ${url}`);
  else console.log(`  note: ${what}: ${severity} ${url} ${ACCEPTED[id] ?? ''}`);
}

async function secrets() {
  const files = (await output('git', ['ls-files', '-z'])).split('\0').filter((f) => f && !/(^|\/)package-lock\.json$/.test(f) && f !== 'scripts/security/scan.mjs');
  let read = 0;
  for (const file of files) {
    if (statSync(file).size > 5_000_000) continue;
    const text = readFileSync(file, 'utf8');
    if (text.includes('\0')) continue; // pictures
    read++;
    text.split('\n').forEach((line, i) => {
      for (const [name, pattern] of Object.entries(SECRETS)) if (name !== 'private key' && pattern.test(line) && !PUBLIC.test(line)) problems.push(`${file}:${i + 1}: ${name}`);
    });
    if (SECRETS['private key'].test(text)) problems.push(`${file}: private key`);
  }
  return `${read} files`;
}

const results = await Promise.allSettled([dotnetPackages(), npmPackages('web'), npmPackages('tools/db-local'), secrets()]);
for (const r of results) {
  if (r.status === 'fulfilled') console.log(`checked ${r.value}`);
  else problems.push(`not checked: ${r.reason.message.split('\n')[0]}`);
}
for (const p of problems) console.error(`PROBLEM ${p}`);
console.log(problems.length ? `${problems.length} problem(s)` : 'Nothing found.');
process.exit(problems.length ? 1 : 0);
