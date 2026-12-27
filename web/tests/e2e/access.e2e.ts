import { randomUUID } from 'node:crypto';
import { cash, Counter, expect, line, medicine, movements, ok, openDrawer, sell, send, test, type Sale } from './counter.ts';
import { PASSWORD } from './environment.ts';
import { branchId, Journey, ownerToken, type User } from './pharmacy.ts';

// US-10-20-AC1, US-10-21, US-10-23
test('E2E-17 language and theme are kept for the user, and the point of sale is mirrored', async ({ journey, page, colleague }) => {
  const m = await medicine({ packPrice: 50, batches: [{ number: 'B1', expires: 300, units: 30 }] });
  const cashier = await journey.user('CASHIER');
  await openDrawer(cashier);
  await journey.signIn(cashier.email);
  const html = page.locator('html');
  const other = journey.language === 'ar' ? 'en' : 'ar';
  await expect(html).toHaveAttribute('dir', journey.language === 'ar' ? 'rtl' : 'ltr');

  await page.getByRole('button', { name: { ar: 'العربية', en: 'English' }[other], exact: true }).click();
  await expect(html).toHaveAttribute('dir', other === 'ar' ? 'rtl' : 'ltr');
  const saved = page.waitForResponse((r) => r.url().endsWith('/me/preferences') && r.request().method() === 'PUT' && (r.request().postData() ?? '').includes('Dark'));
  await page.getByRole('combobox', { name: new Journey(page, other).t('navigation:theme') }).selectOption('dark');
  expect((await saved).status()).toBe(200);
  await page.reload();
  await expect(html).toHaveAttribute('lang', other);
  await expect(html).toHaveClass(/dark/);

  // The next session, at another computer that still has the first language.
  const elsewhere = await colleague();
  await elsewhere.page.goto('/login');
  await expect(elsewhere.page.locator('html')).toHaveAttribute('lang', journey.language);
  await elsewhere.journey.submitSignIn(cashier.email, PASSWORD);
  await expect(elsewhere.page.locator('html')).toHaveAttribute('lang', other);
  await expect(elsewhere.page.locator('html')).toHaveClass(/dark/);

  const counter = new Counter(new Journey(elsewhere.page, other));
  await counter.open();
  await counter.add(m);
  const [cart, totals] = [(await counter.lines(m).boundingBox())!, (await counter.totals().boundingBox())!];
  expect(totals.x < cart.x, 'the totals are at the end of the line').toBe(other === 'ar');
  await counter.takeCash('50');
  await counter.completeSale();
  expect((await counter.printed()).direction).toBe('rtl'); // the language of the receipt belongs to the branch, not to the user
});

// US-02-10, US-01-10, CS-07, CS-08
test('E2E-18 pages and records that a cashier may not see say so and show nothing', async ({ journey, page }) => {
  const m = await medicine({ packPrice: 50, batches: [{ number: 'B1', expires: 300, units: 30 }] });
  const cashier = await journey.user('CASHIER');
  const sale = await sell(cashier, await openDrawer(cashier), 50, [line(m, 1)]);
  await journey.signIn(cashier.email);
  const [main, own] = [page.getByRole('main'), await branchId()];

  for (const path of ['/audit', '/settings/users', `/b/${own}/reports/profit`, `/b/${own}/controlled-register`]) {
    await page.goto(path);
    await expect(journey.text('errors:IDENTITY.PERMISSION_DENIED'), path).toBeVisible();
    await expect(main.getByRole('table'), path).toHaveCount(0);
  }

  await page.goto(`/b/${own}/sales/${sale.id}`);
  await expect(page.getByRole('heading', { name: sale.invoiceNumber })).toBeVisible();
  await page.goto(`/b/${own}/sales/${randomUUID()}`); // the sale of another pharmacy is as unknown as this one
  await expect(journey.text('errors:COMMON.NOT_FOUND')).toBeVisible();

  const foreign = randomUUID(); // there is one branch; the 403 for a real one is in the integration tests
  const refused = page.waitForResponse((r) => r.url().includes(`/branches/${foreign}/`));
  await page.goto(`/b/${foreign}/sales/${sale.id}`);
  expect((await refused).status()).toBe(404);
  await expect(journey.text('errors:ORG.BRANCH_NOT_FOUND')).toBeVisible();
  await expect(main).not.toContainText(sale.invoiceNumber);
});

interface Problem {
  requiredOverride?: { permission: string; contextType: string; contextHash: string };
}

// US-10-04-AC2, US-10-04-AC3
test('E2E-19 the owner finds a void, its approval and an adjustment in the audit log', async ({ journey, page }) => {
  const m = await medicine({ packPrice: 50, batches: [{ number: 'B1', expires: 300, units: 30 }] });
  const [cashier, manager, keeper] = [await journey.user('CASHIER'), await journey.user('MANAGER'), await journey.user('INVENTORY')];
  const sale = await sell(cashier, await openDrawer(cashier), 50, [line(m, 1)], [cash(50)]);
  const reason = 'Wrong customer cart scanned';
  const { requiredOverride } = (await send<Problem>(cashier.token, 'POST', `/sales/${sale.id}/void`, { reason })).body;
  const { managerOverrideId: overrideId } = await ok<{ managerOverrideId: string }>(cashier.token, 'POST', '/auth/override', { overriderEmail: manager.email, password: PASSWORD, ...requiredOverride });
  await ok<Sale>(cashier.token, 'POST', `/sales/${sale.id}/void`, { reason, overrideId });

  const { items: batches } = await ok<{ items: { id: string }[] }>(await ownerToken(), 'GET', `/inventory/batches?medicineId=${m.id}`);
  const lines = [{ batchId: batches[0].id, direction: 'Decrease', quantity: 2, reasonCode: 'CountCorrection', note: 'Counted again' }];
  const draft = await send<{ id: string }>(keeper.token, 'POST', '/inventory/adjustments', { note: 'Shelf count', lines });
  expect(draft.status).toBe(201);
  await ok(keeper.token, 'POST', `/inventory/adjustments/${draft.body.id}/submit`, {}, draft.etag);
  expect((await movements(m)).filter((x) => x.sourceDocumentId === draft.body.id).map((x) => x.quantityDelta)).toEqual([-2]);

  const owner = await journey.user('OWNER');
  await journey.signIn(owner.email);
  await journey.menu('audit').click();
  const rows = page.getByRole('table', { name: journey.t('audit:title') }).getByRole('row');
  const open = async (code: string, by: User) => {
    await journey.field('audit:actor').selectOption(by.id);
    await journey.field('audit:event').selectOption(code);
    await expect(rows).toHaveCount(2); // with the header: only the entry of this journey
    await expect(rows.nth(1)).toContainText(by.fullName);
    await rows.nth(1).getByRole('button').click();
    return page.getByRole('dialog');
  };

  const voided = await open('SALES.SALE_VOIDED', cashier);
  for (const text of [reason, sale.invoiceNumber, manager.id]) await expect(voided).toContainText(text);
  await journey.button('common:close', voided).click();
  const approved = await open('IDENTITY.OVERRIDE_CONSUMED', cashier);
  for (const text of [manager.id, sale.id]) await expect(approved).toContainText(text);
  await journey.button('common:close', approved).click();
  await expect(await open('INVENTORY.ADJUSTMENT_POSTED', keeper)).toContainText(draft.body.id);
});
