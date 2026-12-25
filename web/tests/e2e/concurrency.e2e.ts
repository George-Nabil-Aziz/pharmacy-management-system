import type { Page } from '@playwright/test';
import { expect, medicine, movements, openDrawer, reportOf, salesOf, stock, test } from './counter.ts';

/** Everybody waits here until all have arrived. */
function barrier(expected: number): () => Promise<void> {
  let open!: () => void;
  const all = new Promise<void>((resolve) => (open = resolve));
  let arrived = 0;
  return () => {
    if (++arrived === expected) open();
    return all;
  };
}

const SALES = /\/api\/v1\/branches\/[^/]+\/sales$/;

/** Runs before a sale is sent. */
const beforeSale = (page: Page, wait: () => Promise<void>) =>
  page.route(SALES, async (route) => {
    if (route.request().method() === 'POST') await wait();
    await route.continue();
  });

// CS-01, US-06-14-AC1, US-04-04-AC6
test('E2E-C1 two cashiers sell the last tablet at the same moment: one receipt, one refusal', async ({ journey, page, counter, colleague }) => {
  const m = await medicine({ packPrice: 50, batches: [{ number: 'B1', expires: 300, units: 1 }] });
  const users = [await journey.user('CASHIER'), await journey.user('CASHIER')];
  const drawers = [await openDrawer(users[0]), await openDrawer(users[1])];
  const counters = [counter, await colleague()];
  const together = barrier(2);
  await beforeSale(page, together);
  await beforeSale(counters[1].page, together);
  for (const [i, c] of counters.entries()) {
    await c.journey.signIn(users[i].email);
    await c.open();
    await c.add(m);
    await expect(c.quantity(c.lines(m), m)).toHaveValue('1');
    await expect(c.unit(c.lines(m), m)).toHaveValue('BaseUnit');
    await c.takeCash('5');
  }
  const answers = await Promise.all(
    counters.map(async (c) => {
      const answer = c.page.waitForResponse((r) => SALES.test(r.url()) && r.request().method() === 'POST');
      await c.completeButton().click();
      return (await answer).status();
    }),
  );
  expect([...answers].sort()).toEqual([201, 409]);
  const [winner, loser] = answers[0] === 201 ? [0, 1] : [1, 0];

  await expect(counters[winner].completed()).toBeVisible();
  const sale = await counters[winner].lastSale();
  expect((await counters[winner].printed()).text).toContain(sale.invoiceNumber);

  // The other one learns that nothing is left, and nothing is printed.
  const { journey: his, page: hisPage } = counters[loser];
  await expect(hisPage.getByRole('alert').filter({ hasText: his.t('errors:INVENTORY.INSUFFICIENT_STOCK') })).toBeVisible();
  await expect(counters[loser].lines(m).getByRole('alert')).toContainText(his.t('pos:noneAvailable'));
  await expect(counters[loser].payButton()).toBeDisabled();
  await expect(counters[loser].completed()).toHaveCount(0);
  expect(await counters[loser].prints()).toBe(0);

  expect(await stock(m)).toEqual({ B1: 0 });
  expect((await movements(m)).map((x) => [x.type, x.quantityDelta])).toEqual([['Sale', -1]]);
  expect((await salesOf(m)).map((s) => s.invoiceNumber)).toEqual([sale.invoiceNumber]);
  expect((await reportOf(drawers[winner])).cashSales).toBe(5);
  expect((await reportOf(drawers[loser])).cashSales).toBe(0);
});

// CS-11, US-06-14-AC2
test('E2E-C2 a double click and a lost answer record one sale each', async ({ journey, page, counter }) => {
  const m = await medicine({ packPrice: 50, batches: [{ number: 'B1', expires: 300, units: 100 }] });
  const cashier = await journey.user('CASHIER');
  const drawer = await openDrawer(cashier);
  await journey.signIn(cashier.email);
  await counter.open();

  await counter.add(m);
  await counter.takeCash('50');
  await counter.completeButton().dblclick();
  await expect(counter.completed()).toBeVisible();
  const first = await counter.lastSale();
  await counter.printed();
  expect(await salesOf(m)).toHaveLength(1);
  expect(await stock(m)).toEqual({ B1: 90 });

  // The server records the sale, but the connection breaks before the answer arrives.
  const sent: { key: string; body: string | null }[] = [];
  let recorded = '';
  await page.route(SALES, async (route) => {
    const request = route.request();
    if (request.method() !== 'POST') return route.continue();
    sent.push({ key: request.headers()['idempotency-key'], body: request.postData() });
    if (sent.length > 1) return route.continue();
    recorded = await (await route.fetch()).text();
    return route.abort('connectionreset');
  });
  await counter.add(m);
  await counter.takeCash('60');
  await counter.completeButton().click();
  await expect(journey.text('pos:pending.title')).toBeVisible();
  await expect(counter.completed()).toHaveCount(0);
  await page.reload(); // even that does not lose it
  await expect(journey.text('pos:pending.title')).toBeVisible();
  const replay = page.waitForResponse((r) => SALES.test(r.url()) && r.request().method() === 'POST');
  await journey.button('pos:pending.repeat').click();
  const answer = await replay;
  expect(answer.status()).toBe(201);
  expect(answer.headers()['idempotency-replayed']).toBe('true');
  expect(await answer.json()).toEqual(JSON.parse(recorded));
  await expect(counter.completed()).toBeVisible();
  const second = await counter.lastSale();
  expect((await counter.printed()).text).toContain(second.invoiceNumber);

  expect(sent).toHaveLength(2);
  expect(sent[1]).toEqual(sent[0]);
  expect(second.invoiceNumber).not.toBe(first.invoiceNumber);
  expect((await salesOf(m)).map((s) => s.invoiceNumber).sort()).toEqual([first.invoiceNumber, second.invoiceNumber].sort());
  expect((await movements(m)).map((x) => x.quantityDelta)).toEqual([-10, -10]);
  expect(await stock(m)).toEqual({ B1: 80 });
  expect(await reportOf(drawer)).toMatchObject({ cashSales: 100, expectedCash: 600, sales: { saleCount: 2 } });
});
