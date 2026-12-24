import { describe, expect, it } from 'vitest';

const files = import.meta.glob<Record<string, unknown>>('./locales/*/*.json', { eager: true, import: 'default' });
const modules = import.meta.glob<string>('./**/*.ts', { eager: true, query: '?raw', import: 'default' });
const sources = import.meta.glob<string>('./**/*.tsx', { eager: true, query: '?raw', import: 'default' });

function keys(value: Record<string, unknown>, prefix = ''): string[] {
  return Object.entries(value).flatMap(([k, v]) => (typeof v === 'object' && v !== null ? keys(v as Record<string, unknown>, `${prefix}${k}/`) : [`${prefix}${k}`]));
}

describe('translations (US-10-21-AC1, FR-10-044)', () => {
  it('has the same keys in Arabic and English', () => {
    const paths = Object.keys(files);
    expect(paths.length).toBeGreaterThan(0);
    for (const path of paths) {
      const twin = path.includes('/ar/') ? path.replace('/ar/', '/en/') : path.replace('/en/', '/ar/');
      expect(keys(files[twin] ?? {}).sort(), twin).toEqual(keys(files[path]).sort());
    }
  });

  it('has no text written directly in the markup', () => {
    for (const [path, source] of Object.entries(sources)) {
      if (path.includes('.test.')) continue;
      expect(source.match(/>\s*[A-Za-z\u0600-\u06FF][^<>{}=;()]*<\//g) ?? [], path).toEqual([]);
    }
  });

  it('names every file of texts it uses, because only named files are loaded (FR-10-044)', () => {
    const namespaces = [...new Set(Object.keys(files).map((path) => path.split('/').at(-1)!.replace('.json', '')))];
    const always = ['common', 'errors']; // loaded at the start
    let checked = 0;
    for (const [path, source] of Object.entries({ ...sources, ...modules })) {
      if (path.includes('.test.')) continue;
      const named = [...source.matchAll(/useTranslation\(([^)]*)\)/g)].flatMap(([, names]) => [...names.matchAll(/'(\w+)'/g)].map(([, n]) => n));
      const used = [...source.matchAll(new RegExp(`['"\`](${namespaces.join('|')}):`, 'g'))].map(([, n]) => n);
      checked += used.length;
      expect(used.filter((n) => !always.includes(n) && !named.includes(n)), path).toEqual([]);
    }
    expect(checked).toBeGreaterThan(50);
  });

  it('uses only direction-neutral spacing (FR-10-045)', () => {
    for (const [path, source] of Object.entries(sources)) {
      if (path.includes('.test.')) continue;
      expect(source.match(/[\s"'`:](?:m[lr]|p[lr]|left|right|text-(?:left|right))-?[\w[\]]*(?=[\s"'`])/g)?.filter((m) => /-(\d|left|right|auto|\[)/.test(m)) ?? [], path).toEqual([]);
    }
  });
});
