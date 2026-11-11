#!/usr/bin/env node
// Writes the single-pharmacy "scope note" into every spec (section 4.1) and every user story, listing exactly
// which deferred items (docs/roadmap/DEFERRED-SCOPE.md) touch it. Idempotent: notes live between markers.
// Usage (from repo root): node scripts/docs/gen-scope-notes.mjs
import fs from 'node:fs';
import path from 'node:path';
import { ITEMS, OPEN } from './scope-items.mjs';

const root = process.argv[2] || process.cwd();
const docs = path.join(root, 'docs');
const S0 = '<!-- scope-note:start -->';
const S1 = '<!-- scope-note:end -->';
const strip = (t) => t.replace(new RegExp(`${S0}[\\s\\S]*?${S1}\\n?`, 'g'), '').replace(/^> \*\*Status: Deferred[^\n]*\n/gm, '').replace(/^> \*\*Amended 2026-11-11[^\n]*\n/gm, '');
const dsLink = (from) => path.relative(path.dirname(from), path.join(docs, 'roadmap', 'DEFERRED-SCOPE.md')).replaceAll('\\', '/');
const cap = (arr, n = 30) => (arr.length > n ? `${arr.slice(0, n).join(', ')} (+${arr.length - n} more)` : arr.join(', '));

// ---------- stories ----------
let storyCount = 0; const perItem = {};
for (const epic of fs.readdirSync(path.join(docs, 'stories')).filter((d) => d.startsWith('EPIC-'))) {
  const ss = epic.slice(5, 7);
  for (const f of fs.readdirSync(path.join(docs, 'stories', epic)).filter((x) => /^US-\d\d-\d\d-.*\.md$/.test(x))) {
    const p = path.join(docs, 'stories', epic, f);
    const id = f.slice(0, 8);
    const raw = fs.readFileSync(p, 'utf8');
    const t = strip(raw);
    // split into AC blocks
    const acs = [...t.matchAll(/^###\s+(US-\d\d-\d\d-AC\d+):[^\n]*\n([\s\S]*?)(?=^###\s|^##\s)/gm)].map((m) => ({ id: m[1].split('-').pop(), body: m[0] }));
    const ts = [...t.matchAll(/^\|\s*(TS-\d\d-\d{3})\s*\|([^\n]*)/gm)].map((m) => ({ id: m[1], row: m[2] }));
    const bullets = [];
    for (const item of ITEMS) {
      const acHits = acs.filter((a) => item.re.test(a.body)).map((a) => a.id);
      const tsHits = ts.filter((x) => item.re.test(x.row)).map((x) => x.id);
      const anyHit = item.re.test(t);
      if (!anyHit) continue;
      const where = [];
      if (acHits.length) where.push(`acceptance criteria ${cap(acHits)}`);
      if (tsHits.length) where.push(`test scenarios ${cap(tsHits)}`);
      if (!where.length) where.push('preconditions, rules or notes');
      bullets.push(`> - **${item.id} ${item.name}** — affects ${where.join('; ')}: ${item.note}`);
      (perItem[item.id] ||= new Set()).add(id);
    }
    for (const o of OPEN) {
      if ((o.storyIds || []).includes(id) || (o.epics || []).includes(ss)) {
        bullets.push(`> - **${o.id} ${o.name}${o.decided ? '' : ' (open question)'}** — ${o.note}`);
        (perItem[o.id] ||= new Set()).add(id);
      }
    }
    let out = t;
    if (bullets.length) {
      const block = `${S0}\n> **Scope note (single-pharmacy decision, 2026-11-11):** the following deferred items touch this story. The acceptance criteria stay as written and are implemented when the item is added back (see [DEFERRED-SCOPE.md](${dsLink(p)})).\n>\n${bullets.join('\n')}\n${S1}\n`;
      const lines = t.split('\n');
      const h = lines.findIndex((l) => /^#\s/.test(l));
      // place after the metadata table? keep directly under the title, below any existing banners
      let at = h + 1;
      while (lines[at] === '' || lines[at]?.startsWith('> ')) at++;
      // re-add the original banners (stripped above) by reading them from raw
      out = raw.replace(new RegExp(`${S0}[\\s\\S]*?${S1}\\n?`, 'g'), '');
      const rawLines = out.split('\n');
      const rh = rawLines.findIndex((l) => /^#\s/.test(l));
      let ra = rh + 1;
      while (rawLines[ra] === '' || rawLines[ra]?.startsWith('> ')) ra++;
      rawLines.splice(ra, 0, ...block.trimEnd().split('\n'), '');
      out = rawLines.join('\n');
      storyCount++;
    } else {
      out = raw.replace(new RegExp(`${S0}[\\s\\S]*?${S1}\\n?`, 'g'), '');
    }
    if (out !== raw) fs.writeFileSync(p, out);
  }
}

// ---------- specs ----------
const specsDir = path.join(docs, 'specs');
let specCount = 0; const specReport = [];
for (const f of fs.readdirSync(specsDir).filter((x) => /^SPEC-\d\d-.*\.md$/.test(x)).sort()) {
  const p = path.join(specsDir, f);
  const ss = f.slice(5, 7);
  const raw = fs.readFileSync(p, 'utf8');
  const t = raw.replace(new RegExp(`${S0}[\\s\\S]*?${S1}\\n?`, 'g'), '');
  const frRows = t.split('\n').filter((l) => new RegExp(`^\\|\\s*FR-${ss}-\\d{3}\\s*\\|`).test(l));
  const lines = [];
  for (const item of ITEMS) {
    const frs = frRows.filter((l) => item.re.test(l)).map((l) => l.match(/FR-\d\d-\d{3}/)[0]);
    const inSpec = item.re.test(t.replace(/^## 4\.[\s\S]*?(?=^## 5\.)/m, ''));
    if (!frs.length && !inSpec) continue;
    lines.push(`| ${item.id} | ${item.name} | ${frs.length ? cap(frs) : '— (rules, data or notes only)'} | ${item.note.replaceAll('|', '/')} |`);
  }
  for (const o of OPEN) if ((o.specs || []).includes(ss)) lines.push(`| ${o.id} | ${o.name}${o.decided ? '' : ' (**open question**)'} | see affected stories | ${o.note.replaceAll('|', '/')} |`);
  let block = '';
  if (lines.length) {
    block = `${S0}\n### 4.1 Deferred scope (single-pharmacy decision, 2026-11-11)\n\nThe first release serves one pharmacy on a server without containers ([ADR-011](../architecture/decisions/ADR-011-SINGLE-PHARMACY-DEPLOYMENT.md)). Nothing below is removed from this specification: the requirements stay as written and are implemented when the item is added back, following the procedure in [DEFERRED-SCOPE.md](${dsLink(p)}).\n\n| Item | Name | Requirements in this spec that mention it | First-release behavior |\n|---|---|---|---|\n${lines.join('\n')}\n${S1}\n\n`;
    specCount++;
  }
  const idx = t.search(/^## 5\./m);
  if (idx < 0) throw new Error('no section 5 in ' + f);
  const out = t.slice(0, idx) + block + t.slice(idx);
  if (out !== raw) fs.writeFileSync(p, out);
  specReport.push(`${f.slice(0, 7)}: ${lines.length} items`);
}
console.log(`stories with a scope note: ${storyCount} of 223`);
console.log(`specs with section 4.1: ${specCount} of 10 (${specReport.join('; ')})`);
for (const [k, v] of Object.entries(perItem).sort()) console.log(`  ${k}: ${v.size} stories`);
