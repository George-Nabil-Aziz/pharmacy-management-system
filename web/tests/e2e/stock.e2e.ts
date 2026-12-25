import type { Locator, Page } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { auditOf, Counter, expect, line, medicine, ok, openDrawer, sell, stock, test } from './counter.ts';
import { ownerToken, unique } from './pharmacy.ts';

const cells = async (row: Locator) => (await row.locator('td').allInnerTexts()).map((text) => text.replace(/[\u200e\u200f\u061c]/g, '').trim());
const table = ({ journey, page }: Counter, key: string) => page.getByRole('table', { name: journey.t(key), exact: true });

interface Batch {
  id: string;
  batchNumber: string;
  expiryDate: string;
  sellingPriceOverride: number | null;
}

/** On a phone only the tables may be wider than the screen, each inside its own frame. */
async function fitsPhone(page: Page): Promise<void> {
  const size = page.viewportSize()!;
  await page.setViewportSize({ width: 375, height: 700 });
  expect(await page.evaluate<number>('document.documentElement.scrollWidth'), page.url()).toBeLessThanOrEqual(375);
  await page.setViewportSize(size);
}

// US-04-01-AC1, US-04-07-AC1, AC3, AC4, US-04-08-AC1, AC3, US-04-14-AC1, AC2, AC3, US-04-16-AC1, AC6, US-04-18-AC1, AC6, NFR-04-011
test('E2E-26 stock is looked up, corrected and watched', async ({ journey, page, counter, colleague }) => {
  test.slow(); // four people, one after the other
  const [first, second, expired] = ['A', 'B', 'C'].map((letter) => `${letter}${unique()}`);
  const m = await medicine({ packSize: 10, packPrice: 50, batches: [{ number: first, expires: 200, units: 100, cost: 2 }, { number: second, expires: 400, units: 40, cost: 2.5 }, { number: expired, expires: -3, units: 3, cost: 2 }] });
  const { code } = await ok<{ code: string }>(await ownerToken(), 'GET', `!/catalog/medicines/${m.id}`);
  const batches = async () => Object.fromEntries((await ok<{ items: Batch[] }>(await ownerToken(), 'GET', `/inventory/batches?medicineId=${m.id}`)).items.map((b) => [b.batchNumber, b]));
  const [cashier, keeper, manager, owner] = [await journey.user('CASHIER'), await journey.user('INVENTORY'), await journey.user('MANAGER'), await journey.user('OWNER')];
  const sale = await sell(cashier, await openDrawer(cashier), 100, [line(m, 2)]);

  // The cashier sees quantities, but neither values nor batches.
  const other = await colleague();
  await other.journey.signIn(cashier.email);
  await other.journey.menu('stockLevels').click();
  await other.journey.field('stock:search').fill(m.name);
  const seen = table(other, 'stock:overview.title').getByRole('row').filter({ hasText: m.name });
  await expect(seen).toHaveCount(1);
  await expect(other.page.getByRole('columnheader', { name: journey.t('stock:value'), exact: true })).toHaveCount(0);
  await expect(other.journey.menu('batches')).toHaveCount(0);

  // The keeper: overview, stock card, batch.
  await journey.signIn(keeper.email);
  await journey.menu('stockLevels').click();
  await journey.field('stock:search').fill(m.name);
  const row = table(counter, 'stock:overview.title').getByRole('row').filter({ hasText: m.name });
  await expect(row).toHaveCount(1);
  expect((await cells(row)).slice(1, 7)).toEqual(['123', '0', '120', '0', '3', '0']);
  expect((await cells(row)).at(-1)).toContain('266.00'); // 80 × 2.00, 40 × 2.50 and 3 × 2.00
  await fitsPhone(page);
  await row.getByRole('link', { name: m.name }).click();

  const card = table(counter, 'stock:card.title');
  await expect(card.locator('tbody tr')).toHaveCount(4);
  await fitsPhone(page);
  await journey.field('stock:card.type').selectOption('Sale');
  await expect(card.locator('tbody tr')).toHaveCount(1);
  const sold = await cells(card.locator('tbody tr'));
  expect(sold.slice(2, 7)).toEqual([first, journey.t('stock:types.Sale'), '-20', '80', sale.invoiceNumber]);
  await expect(journey.button('stock:card.download')).toHaveCount(0); // needs reports.export

  await card.getByRole('link', { name: first }).click();
  await expect(journey.text('stock:detail.locked')).toBeVisible(); // it was sold from
  await expect(journey.button('stock:detail.correct')).toHaveCount(0);

  await journey.menu('batches').click();
  await journey.field('stock:batches.searchNumber').fill(second);
  await page.getByRole('link', { name: second }).click();
  await journey.button('stock:detail.correct').click();
  await journey.field('stock:expiryDate', counter.dialog()).fill('09/2029');
  await journey.field('common:reason', counter.dialog()).fill('Typo at receiving, the pack shows 09/2029');
  await journey.button('common:save', counter.dialog()).click();
  await expect(journey.text('common:saved')).toBeVisible();
  const corrected = (await batches())[second];
  expect(corrected.expiryDate).toBe('2029-09-30');
  expect(await auditOf(corrected.id)).toContain('INVENTORY.BATCH_METADATA_UPDATED');
  await expect(journey.button('stock:detail.setPrice')).toHaveCount(0); // needs catalog.prices.update
  await fitsPhone(page);

  // Levels: set for one medicine, seen on the list of what to order, then replaced with a file.
  await journey.menu('reorderLevels').click();
  await journey.button('stock:reorder.set').click();
  await (await counter.find(counter.dialog().getByRole('combobox'), m.name)).click();
  await journey.field('stock:reorder.minUnits', counter.dialog()).fill('150');
  await journey.field('stock:reorder.maxUnits', counter.dialog()).fill('305');
  await journey.button('common:save', counter.dialog()).click();
  await expect(counter.dialog()).toHaveCount(0);
  await journey.menu('lowStock').click();
  const low = table(counter, 'stock:low.title').getByRole('row').filter({ hasText: m.name });
  await expect(low).toHaveCount(1);
  expect((await cells(low)).slice(1, 6)).toEqual(['120', '150', '305', '185', '19']);
  await fitsPhone(page);

  await journey.menu('reorderLevels').click();
  await journey.button('stock:import.title').click();
  const choose = counter.dialog().locator('input[type=file]');
  const file = (rows: string) => ({ name: 'levels.csv', mimeType: 'text/csv', buffer: Buffer.from(`medicineCode,minQuantity,maxQuantity\n${rows}\n`) });
  await choose.setInputFiles(file(`${code},20,10`));
  await expect(table(counter, 'stock:import.errors').locator('tbody tr')).toHaveText(new RegExp(`2.*minQuantity.*${journey.t('errors:INVENTORY.REORDER_SETTING_INVALID')}`));
  await choose.setInputFiles(file(`${code},20,200`));
  await expect(journey.text('stock:import.done', { count: 1 })).toBeVisible();
  await journey.button('common:close', counter.dialog()).click();
  await journey.menu('lowStock').click();
  await expect(page.getByRole('heading', { level: 1, name: journey.t('stock:low.title') })).toBeVisible();
  await expect(low).toHaveCount(0);

  // The manager gives the old packs their own price and takes the card as a file.
  await page.context().clearCookies();
  await journey.signIn(manager.email);
  await page.goto(`/catalog/medicines/${m.id}`);
  await journey.link('catalog:stockCard').click();
  await expect(card.locator('tbody tr')).toHaveCount(4);
  const saved = page.waitForEvent('download');
  await journey.button('stock:card.download').click();
  const text = readFileSync(await (await saved).path(), 'utf8');
  expect(text.startsWith('\uFEFF')).toBe(true);
  expect(text).toContain(journey.language === 'ar' ? 'رقم التشغيلة' : 'Balance after');
  expect(text).toContain(sale.invoiceNumber);
  await card.getByRole('link', { name: second }).first().click();
  await journey.button('stock:detail.setPrice').click();
  await journey.field('stock:detail.packPrice', counter.dialog()).fill('45.5');
  await journey.button('common:save', counter.dialog()).click();
  await expect(journey.text('common:saved')).toBeVisible();
  expect((await batches())[second].sellingPriceOverride).toBe(45.5);

  // The owner checks every balance. The journey in the other language may be checking at the same moment.
  await page.context().clearCookies();
  await journey.signIn(owner.email);
  await journey.menu('reconciliation').click();
  await expect(async () => {
    await journey.button('stock:reconciliation.start').click();
    await expect(page).toHaveURL(/\/stock\/reconciliation\/.+/, { timeout: 5000 });
  }).toPass();
  await expect(journey.text('stock:findings.empty')).toBeVisible();
  await fitsPhone(page);
  expect(await stock(m)).toEqual({ [first]: 80, [second]: 40, [expired]: 3 });
});
