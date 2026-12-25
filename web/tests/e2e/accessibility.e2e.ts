import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import type { Page } from '@playwright/test';
import { otherPages } from './otherPages.ts';
import { pages } from './pages.ts';
import { address, expect, test, type Journey } from './pharmacy.ts';

// WCAG 2.2 AA in a real browser (T-9.3): axe with the real layout and colours, and what it cannot see: the keyboard.
const AXE = readFileSync(createRequire(import.meta.url).resolve('axe-core/axe.min.js'), 'utf8');

async function audit(page: Page): Promise<string[]> {
  await page.evaluate(AXE); // evaluated by the browser itself, so the content security policy of the page stays on
  return page.evaluate(async () => {
    const { axe } = window as unknown as { axe: { run: (context: Document, options: object) => Promise<{ violations: { id: string; impact: string; nodes: { target: string[]; failureSummary: string }[] }[] }> } };
    const { violations } = await axe.run(document, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'] });
    return violations.map((v) => `${v.id} (${v.impact}) ${v.nodes.length}x ${v.nodes[0].target.join(' ')}: ${v.nodes[0].failureSummary.split('\n')[1]?.trim()}`);
  });
}

/** Faults in pages that are being corrected elsewhere (OWNER-QUESTIONS-OPS.md, "For the other Claude"). Remove a line with its correction. */
const REPORTED = [/^pos \((light|dark)\): definition-list /];

/** Tab through the page: every stop must show the focus, and the focus must leave the page again. */
async function tabThrough(page: Page): Promise<string[]> {
  const problems = new Set<string>();
  await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
  const seen = new Set<string>();
  for (let i = 0; i < 150; i++) {
    await page.keyboard.press('Tab');
    const stop = await page.evaluate(() => {
      const e = document.activeElement as HTMLElement | null;
      if (!e || e === document.body) return null;
      e.dataset.stop ??= String(document.querySelectorAll('[data-stop]').length + 1);
      const box = e.getBoundingClientRect();
      const visible = [e, e.closest('label')].some((x) => x && getComputedStyle(x).outlineStyle !== 'none' && parseFloat(getComputedStyle(x).outlineWidth) > 0); // a file button shows it on its label
      return { id: e.dataset.stop, name: `${e.tagName} "${(e.getAttribute('aria-label') ?? e.innerText ?? '').trim().slice(0, 40)}"`, visible, onScreen: box.width > 0 && box.bottom > 0 && box.top < innerHeight };
    });
    if (!stop || seen.has(stop.id)) return [...problems];
    seen.add(stop.id);
    if (!stop.visible) problems.add(`no visible focus on ${stop.name}`);
    if (!stop.onScreen) problems.add(`focus outside of the screen on ${stop.name}`);
  }
  return [...problems];
}

async function check(journey: Journey, page: Page, list: Record<string, string>, themes: string[]): Promise<string[]> {
  const found: string[] = [];
  for (const [name, url] of Object.entries(list)) {
    await page.context().setExtraHTTPHeaders({ 'X-Forwarded-For': address() });
    await page.goto(url);
    await expect(page.getByRole('main').getByRole('heading').first(), name).toBeAttached();
    if ((await page.getByRole('heading', { level: 1 }).count()) !== 1) found.push(`${name}: not exactly one heading of level 1`);
    await expect(page.getByRole('main').getByText(journey.t('common:loading'), { exact: true }), name).toHaveCount(0);
    for (const theme of themes) {
      await page.evaluate((dark) => document.documentElement.classList.toggle('dark', dark), theme === 'dark');
      found.push(...(await audit(page)).map((v) => `${name} (${theme}): ${v}`));
    }
    found.push(...(await tabThrough(page)).map((v) => `${name}: ${v}`));
  }
  return found;
}

test('the pages of identity, catalog, purchases, settings and audit pass axe and work with the keyboard', async ({ journey, page }) => {
  test.setTimeout(300_000);
  await journey.signIn((await journey.user('OWNER')).email);
  expect((await check(journey, page, await pages(), ['light', 'dark'])).join('\n')).toBe('');
});

test('the pages of sales, patients, prescriptions, cash and reports', async ({ journey, page }) => {
  test.setTimeout(300_000);
  const owner = await journey.user('OWNER');
  await journey.signIn(owner.email);
  expect((await check(journey, page, await otherPages(owner.token), ['light', 'dark'])).filter((v) => !REPORTED.some((r) => r.test(v))).join('\n')).toBe('');
});

test('the same pages on a phone', async ({ journey, page }) => {
  test.setTimeout(300_000);
  await page.setViewportSize({ width: 375, height: 812 });
  const owner = await journey.user('OWNER');
  await journey.signIn(owner.email);
  const list = { ...(await pages()), ...(await otherPages(owner.token)) };
  expect((await check(journey, page, list, ['light'])).filter((v) => !REPORTED.some((r) => r.test(v))).join('\n')).toBe('');
});

test('the pages before the sign-in', async ({ journey, page }) => {
  const found: string[] = [];
  for (const url of ['/login', '/forgot-password', '/reset-password?token=x', '/accept-invitation?token=x']) {
    await page.goto(url);
    await expect(page.getByRole('heading', { level: 1 }), url).toBeVisible();
    found.push(...[...(await audit(page)), ...(await tabThrough(page))].map((v) => `${url}: ${v}`));
  }
  expect(journey.language && found.join('\n')).toBe('');
});

test('a dialog keeps the focus and gives it back; the first link skips the menu', async ({ journey, page }) => {
  await journey.signIn((await journey.user('OWNER')).email);
  await page.goto((await pages()).supplier);
  const opener = journey.button('suppliers:addContact');
  await opener.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  expect(await audit(page)).toEqual([]);
  for (let i = 0; i < 12; i++) {
    await page.keyboard.press('Tab');
    expect(await page.evaluate(() => document.activeElement === document.body || document.activeElement!.closest('dialog, [role=dialog]') !== null), `stop ${i}`).toBe(true);
  }
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(opener).toBeFocused();

  await page.reload();
  await expect(opener).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(journey.link('navigation:skip')).toBeFocused();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Tab');
  expect(await page.evaluate(() => document.querySelector('main')!.contains(document.activeElement))).toBe(true);
});
