import { describe, expect, it } from 'vitest';
import css from './index.css?raw';

const sources = import.meta.glob<string>('./**/*.tsx', { eager: true, query: '?raw', import: 'default' });

const tokens = (block: string) => Object.fromEntries([...block.matchAll(/--([\w-]+): (#[0-9a-f]{6});/g)].map(([, name, value]) => [name, value]));
const light = tokens(css.split(':root {')[1].split('}')[0]);
const dark = { ...light, ...tokens(css.split('.dark {')[1].split('}')[0]) };

/** Relative luminance and contrast of WCAG 2.2. */
function luminance(hex: string): number {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}
function contrast(a: string, b: string): number {
  const [low, high] = [luminance(a), luminance(b)].sort((x, y) => x - y);
  return (high + 0.05) / (low + 0.05);
}

/** Text and background that one element sets itself, for example `bg-accent text-on-accent`. */
function pairsInMarkup(): string[] {
  const pairs = new Set<string>();
  for (const [path, source] of Object.entries(sources)) {
    if (path.includes('.test.')) continue;
    for (const [, classes] of source.matchAll(/['"`]([^'"`\n]*\bbg-[^'"`\n]*)['"`]/g)) {
      const names = (prefix: string) => [...classes.matchAll(new RegExp(`(?:^|\\s)${prefix}-([a-z-]+)(?=\\s|$)`, 'g'))].map(([, n]) => n).filter((n) => n in light);
      for (const text of names('text')) for (const background of names('bg')) pairs.add(`${text} on ${background}`);
    }
  }
  return [...pairs];
}

describe.each([['light', light], ['dark', dark]])('contrast of the %s theme (US-10-23-AC1, FR-10-051, NFR-G-08)', (_, theme) => {
  it('of text is at least 4.5:1', () => {
    // Text without a background of its own stands on the page or on a surface.
    const inherited = ['ink', 'muted', 'accent', 'danger', 'warning'].flatMap((text) => ['page', 'surface'].map((background) => `${text} on ${background}`));
    const pairs = [...inherited, ...pairsInMarkup()];
    expect(pairs.length).toBeGreaterThan(inherited.length + 3);
    expect(pairs.filter((pair) => { const [text, background] = pair.split(' on '); return contrast(theme[text], theme[background]) < 4.5; })).toEqual([]);
  });

  it('of the borders of fields and of the focus outline is at least 3:1', () => {
    for (const line of ['field-line', 'accent']) for (const background of ['page', 'surface']) expect(contrast(theme[line], theme[background]), `${line} on ${background}`).toBeGreaterThanOrEqual(3);
  });
});

it('measures contrast as WCAG does', () => {
  expect(contrast('#000000', '#ffffff')).toBeCloseTo(21);
  expect(contrast('#777777', '#ffffff')).toBeCloseTo(4.48, 2);
});
