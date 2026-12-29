import { mkdirSync } from 'node:fs';
import { pages } from './pages.ts';
import { address, expect, test } from './pharmacy.ts';

const SCREENS = { desktop: { width: 1280, height: 800 }, phone: { width: 375, height: 812 } };

test('a page opened from the menu starts at its top', async ({ journey, page }) => {
  await journey.signIn((await journey.user('OWNER')).email);
  await page.setViewportSize({ width: 1000, height: 500 });
  await journey.menu('audit').click(); // the last entry, so the page has to scroll
  await expect(page.getByRole('heading', { name: journey.t('audit:title') })).toBeInViewport();
});

for (const [screen, viewport] of Object.entries(SCREENS)) {
  test(`every page opens, is translated and fits on a ${screen}`, async ({ journey, page }, info) => {
    test.setTimeout(240_000);
    const owner = await journey.user('OWNER');
    await page.setViewportSize(viewport);
    await journey.signIn(owner.email);
    const problems: string[] = [];
    const pictures = process.env.PHARMACY_E2E_PICTURES;
    if (pictures) mkdirSync(pictures, { recursive: true });
    for (const [name, url] of Object.entries(await pages())) {
      await page.context().setExtraHTTPHeaders({ 'X-Forwarded-For': address() }); // more page loads than one computer may have in a minute
      await page.goto(url);
      await expect(journey.button('navigation:signOut'), name).toBeVisible();
      await expect(page.getByRole('main').getByRole('heading', { level: 1 }), name).toBeVisible();
      // Not a button: it is busy while an action runs, for example a check of the audit log that another journey started.
      await expect(page.locator('[aria-busy=true]:not(button)'), name).toHaveCount(0);
      await expect(page.getByRole('main').getByText(journey.t('common:loading'), { exact: true }), name).toHaveCount(0);
      await page.waitForLoadState('networkidle', { timeout: 3000 }).catch(() => undefined); // only for the picture
      const found = await page.evaluate(() => {
        const width = document.documentElement.clientWidth;
        const list: string[] = [];
        if (document.documentElement.scrollWidth > width + 1) {
          const wide = [...document.querySelectorAll<HTMLElement>('main *, header *')].filter((e) => {
            const r = e.getBoundingClientRect();
            return r.width > 0 && (r.right > width + 1 || r.left < -1) && !e.closest('.overflow-x-auto');
          });
          list.push(`wider than the screen (${document.documentElement.scrollWidth} > ${width}): ${wide.slice(0, 3).map((e) => `${e.tagName}.${e.className}`).join(' | ')}`);
        }
        // A missing text shows its key, for example "receipts.line.batch"
        const keys = document.body.innerText.match(/\b[a-z][A-Za-z]+(?:\.[a-zA-Z]+)+\b(?!@)/g)?.filter((k) => !/\.(eg|com|local|test)$/.test(k) && !k.includes('@'));
        if (keys?.length) list.push(`texts that look like keys: ${[...new Set(keys)].join(', ')}`);
        return list;
      });
      problems.push(...found.map((p) => `${name}: ${p}`));
      if (pictures) await page.screenshot({ path: `${pictures}/${screen}-${info.project.name}-${name}.png`, fullPage: true });
    }
    expect(problems.join('\n')).toBe('');
  });
}
