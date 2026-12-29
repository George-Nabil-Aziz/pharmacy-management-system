import type { Locator } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { card, cash, category, Counter, expect, line, medicine, ok, openDrawer, sell, test } from './counter.ts';
import { ownerToken, unique } from './pharmacy.ts';

interface Day {
  saleCount: number;
  grossSales: number;
  discounts: number;
  salesReturns: number;
  netSales: number;
  netTaxCollected: number;
  voidCount: number;
  voidedAmount: number;
  averageBasket: number | null;
  payments: { method: string; received: number; refunded: number }[];
}

/** In the order of the table and the file, without the average, which cannot be added up. */
function figures(day: Day): number[] {
  const paid = (method: string) => day.payments.find((p) => p.method === method) ?? { received: 0, refunded: 0 };
  return [day.saleCount, day.grossSales, day.discounts, day.salesReturns, day.netSales, day.netTaxCollected, paid('Cash').received, paid('Cash').refunded, paid('Card').received, paid('Card').refunded, day.voidCount, day.voidedAmount];
}

const today = async () => (await ok<{ items: Day[] }>(await ownerToken(), 'GET', '/reports/sales/daily?preset=Today')).items[0];
/** A number of the page or of a file, without the marks that keep its direction. */
const read = (text: string) => Number(text.replace(/[^\d.-]/g, ''));
const cells = async (row: Locator) => row.locator('td, th').allInnerTexts();

test.use({ alone: true });

// US-09-03-AC3; the figures are those of the reference period in SPEC-09 §6.3, with everything on one day
test('E2E-15 the reports show the golden figures, on the screen and in the files', async ({ journey, page, counter, colleague }) => {
  // The prices contain the tax here: 28.50 is 25.00 with 14%. Names and numbers that start with 0 are first in the lists.
  const [name, prefix] = [`0 Golden ${unique()}`, `0-${unique()}`];
  const categoryId = await category(name);
  const a = await medicine({ name: 'A', categoryId, packSize: 1, packPrice: 50, split: false, batches: [{ number: 'A1', expires: 900, units: 200, cost: 35 }, { number: `${prefix}-OLD`, expires: -3, units: 10, cost: 12.5 }] });
  const b = await medicine({ name: 'B', categoryId, packSize: 1, packPrice: 28.5, taxRate: 14, split: false, batches: [{ number: 'B1', expires: 900, units: 200, cost: 15 }] });
  await medicine({ name: 'C', categoryId, packSize: 10, packPrice: 60, batches: [{ number: `${prefix}-SOON`, expires: 10, units: 20, cost: 4 }] });
  const [cashier, manager, pharmacist, accountant, owner] = [await journey.user('CASHIER'), await journey.user('MANAGER'), await journey.user('PHARMACIST'), await journey.user('ACCOUNTANT'), await journey.user('OWNER')];

  const before = await today();
  const drawer = await openDrawer(cashier);
  const s0 = await sell(cashier, drawer, 100, [line(a, 2)]);
  await sell(cashier, drawer, 480, [line(a, 10, 'Pack', { discount: { type: 'Amount', value: 20 } })], [cash(500)], { discountReason: 'Regular customer' });
  await sell(cashier, drawer, 114, [line(b, 4)], [card(114)]);
  const s3 = await sell(cashier, drawer, 50, [line(a, 1)]);
  await ok(manager.token, 'POST', `/sales/${s3.id}/void`, { reason: 'Wrong customer cart scanned' });
  const back = await ok<{ id: string; lines: { id: string }[] }>(cashier.token, 'POST', '/sales-returns', { saleId: s0.id, cashSessionId: drawer, reason: 'Customer changed mind', lines: [{ saleLineId: s0.lines[0].id, quantityBaseUnits: 2 }] });
  await ok(pharmacist.token, 'POST', `/sales-returns/${back.id}/lines/${back.lines[0].id}/disposition`, { disposition: 'Restocked' });

  // Daily sales have no filter, so what was there before is taken off.
  const after = await today();
  const golden = [3, 700, 20, 100, 580, 14, 580, 100, 114, 0, 1, 50];
  expect(figures(after).map((value, i) => Number((value - figures(before)[i]).toFixed(2)))).toEqual(golden);
  expect(after.netSales).toBeCloseTo(after.grossSales - after.discounts - after.salesReturns, 2);

  await journey.signIn(accountant.email);
  await journey.menu('dailySales').click();
  await journey.field('reports:periodLabel').selectOption('Today');
  const daily = page.getByRole('table', { name: journey.t('reports:sales.title') });
  await expect(daily.locator('tbody tr')).toHaveCount(1);
  for (const row of [daily.locator('tbody tr'), daily.locator('tfoot tr')]) {
    const shown = (await cells(row)).slice(1).map(read);
    expect([...shown.slice(0, 10), ...shown.slice(11)]).toEqual(figures(after)); // the 11th is the average
  }
  const dailyFile = await download(counter);
  expect(dailyFile[0]).toContain(journey.t('reports:sales.netSales'));
  for (const row of dailyFile.slice(1, 3)) {
    const values = row.slice(1).map(read);
    expect([...values.slice(0, 10), ...values.slice(11)]).toEqual(figures(after));
  }

  await journey.menu('grossProfit').click();
  await journey.field('reports:periodLabel').selectOption('Today');
  await journey.field('reports:groupBy').selectOption('category');
  const profit = page.getByRole('table', { name: journey.t('reports:profit.title') }).getByRole('row').filter({ hasText: name });
  const earned = [580, 480, 70, 410, 170, 29.31];
  await expect(profit).toHaveCount(1);
  expect((await cells(profit)).slice(1).map(read)).toEqual(earned);
  expect((await rowOf(counter, name)).slice(2, 8).map(read)).toEqual(earned);

  // The owner looks at the stock: 190 × 35.00, 196 × 15.00 and 20 × 4.00 can be sold, 10 × 12.50 have expired.
  const other = await colleague();
  const { journey: own } = other;
  await own.signIn(owner.email);
  await own.menu('stockValue').click();
  await own.field('reports:groupBy').selectOption('category');
  const table = other.page.getByRole('table', { name: own.t('reports:stock.title') });
  await table.getByRole('button', { name: own.t('reports:groups.category') }).click(); // sorts by name
  const value = table.getByRole('row').filter({ hasText: name });
  const worth = [416, 0, 9795, 9670, 0, 125, 0];
  await expect(value).toHaveCount(1);
  expect((await cells(value)).slice(1).map(read)).toEqual(worth);
  expect((await rowOf(other, name)).slice(2, 9).map(read)).toEqual(worth);

  await own.menu('expiringStock').click();
  await own.field('reports:expiry.days').selectOption('30');
  const expiring = other.page.getByRole('table', { name: own.t('reports:expiry.title') });
  await expiring.getByRole('button', { name: own.t('reports:stock.batch') }).click();
  for (const [batch, section, stateOfStock, figuresOfBatch] of [[`${prefix}-OLD`, 'Expired', 'Expired', [10, 125, 500]], [`${prefix}-SOON`, 'NearExpiry', 'Sellable', [20, 80, 120]]] as const) {
    const row = expiring.getByRole('row').filter({ hasText: batch });
    await expect(row).toContainText(own.t(`reports:expiry.sections.${section}`));
    await expect(row).toContainText(own.t(`reports:classes.${stateOfStock}`));
    expect((await cells(row)).slice(-3).map(read)).toEqual(figuresOfBatch);
    expect((await rowOf(other, batch)).slice(-3).map(read)).toEqual(figuresOfBatch);
  }
});

// US-09-19-AC1, US-09-20-AC1, US-09-21-AC1, US-09-04-AC2: the numbers of the screens belong together
test('E2E-30 an owner starts with the figures of today and has the file of a long period made in the background', async ({ journey, page }) => {
  test.setTimeout(150_000); // the job looks for work every 30 seconds
  const [cashier, owner] = [await journey.user('CASHIER'), await journey.user('OWNER')];
  const m = await medicine({ packSize: 1, packPrice: 40, split: false, batches: [{ number: 'D1', expires: 900, units: 10, cost: 25 }] });
  await sell(cashier, await openDrawer(cashier), 80, [line(m, 2)]);
  await journey.signIn(owner.email);

  const day = await today();
  const tile = page.getByRole('listitem').filter({ has: journey.link('dashboard:netSales') });
  await expect(tile.locator('p').nth(1)).toHaveText(new RegExp(day.netSales.toLocaleString('en-US', { minimumFractionDigits: 2 }).replace('.', '\\.')));
  await expect(page.getByRole('img', { name: journey.t('dashboard:trend.summary').split('.')[0] })).toBeVisible();

  await journey.menu('salesAnalysis').click();
  await journey.field('reports:periodLabel').selectOption('Today');
  await journey.field('reports:groupBy').selectOption('paymentMethod');
  const methods = page.getByRole('table', { name: journey.t('reports:analysis.title') });
  await expect(methods.locator('tbody tr')).toHaveCount(2);
  expect(read((await cells(methods.locator('tfoot tr')))[3])).toBeCloseTo(day.netSales + day.netTaxCollected, 2);

  await journey.menu('operatingSummary').click();
  await journey.field('reports:periodLabel').selectOption('Today');
  const summary = page.getByRole('table', { name: journey.t('reports:operating.title') });
  const netSales = summary.getByRole('row').filter({ hasText: journey.t('reports:operating.lines.netSales') }).first();
  await expect(netSales).toBeVisible();
  expect(read((await cells(netSales))[1])).toBe(day.netSales);

  await journey.menu('dailySales').click();
  await journey.field('reports:periodLabel').selectOption('Custom');
  const cairo = new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }); // after midnight there it is still yesterday in UTC
  await journey.field('reports:from').fill(new Date(Date.parse(cairo) - 800 * 86_400_000).toISOString().slice(0, 10));
  await journey.button('reports:inBackground').click();
  await journey.link('exports:open').click();
  const ready = page.getByRole('row').filter({ hasText: journey.t('exports:statuses.Completed') });
  await expect(ready).toHaveCount(1, { timeout: 90_000 });
  const saved = page.waitForEvent('download');
  await ready.getByRole('button').click();
  const text = readFileSync(await (await saved).path(), 'utf8');
  expect(text.trim().split(/\r?\n/)).toHaveLength(803); // 801 days, the headers and the total
  expect(text).toContain(journey.t('reports:sales.netSales'));
});

/** The rows of the file that the button of the report saves. */
async function download({ journey, page }: Counter): Promise<string[][]> {
  const saved = page.waitForEvent('download');
  await journey.button('reports:download').click();
  const file = await saved;
  expect(file.suggestedFilename()).toMatch(/\.csv$/);
  const text = readFileSync(await file.path(), 'utf8');
  expect(text.startsWith('\uFEFF')).toBe(true); // Excel reads Arabic only with it
  return text.slice(1).trim().split(/\r?\n/).map((l) => l.split(','));
}

async function rowOf(counter: Counter, text: string): Promise<string[]> {
  const rows = (await download(counter)).filter((r) => r.some((c) => c.includes(text)));
  expect(rows).toHaveLength(1);
  return rows[0];
}
