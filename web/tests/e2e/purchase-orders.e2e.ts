import { api, branchId, createMedicine, createSupplier, expect, scan, test, unique } from './pharmacy.ts';

test('a storekeeper orders, the manager approves, and the goods arrive in two deliveries', async ({ journey, page }) => {
  test.setTimeout(120_000);
  const { name: supplier } = await createSupplier();
  const medicine = await createMedicine({ packSize: 20 });
  const [keeper, manager] = [await journey.user('INVENTORY'), await journey.user('MANAGER')];
  const signOut = async () => {
    await journey.button('navigation:signOut').click();
    await expect(journey.field('auth:email')).toBeVisible();
  };

  await journey.signIn(keeper.email);
  await journey.menu('purchaseOrders').click();
  await journey.link('purchaseOrders:new').click();
  await expect(page.getByRole('heading', { name: journey.t('purchaseOrders:new') })).toBeVisible(); // the list before it has a field for the supplier too
  await journey.field('purchaseOrders:supplier').fill(supplier);
  await page.getByRole('option', { name: supplier }).click();
  await journey.field('purchaseOrders:scan').click();
  await scan(page, medicine.barcode);
  const ordered = page.getByRole('group', { name: new RegExp(medicine.name) });
  await expect(journey.field('purchaseOrders:line.packs', ordered)).toBeFocused();
  for (const text of ['10', '0', '100']) {
    await page.keyboard.type(text);
    await page.keyboard.press('Enter');
  }
  await expect(journey.field('purchaseOrders:scan')).toBeFocused();
  await journey.button('purchaseOrders:submit.open').click();
  await journey.button('purchaseOrders:submit.confirm', page.getByRole('dialog')).click();
  await expect(journey.text('purchaseOrders:done.submit')).toBeVisible();
  const number = await page.getByRole('heading', { level: 1 }).innerText();
  expect(number).toMatch(/^\w+-PO-\d{4}-\d{6}$/);
  await expect(journey.button('purchaseOrders:steps.approve.open')).toHaveCount(0);
  await signOut();

  await journey.signIn(manager.email);
  await journey.menu('notifications').click();
  await page.getByRole('main').getByRole('link').filter({ hasText: journey.t('notifications:orderPendingApproval.title') }).first().click();
  await expect(page.getByRole('heading', { name: number })).toBeVisible();
  await journey.button('purchaseOrders:steps.approve.open').click();
  await journey.button('purchaseOrders:steps.approve.confirm', page.getByRole('dialog')).click();
  await expect(journey.text('purchaseOrders:done.approve')).toBeVisible();
  await signOut();

  await journey.signIn(keeper.email);
  for (const [packs, outstanding, status] of [['4', '10', 'PartiallyReceived'], ['', '6', 'Received']] as const) {
    await journey.menu('purchaseOrders').click();
    await page.getByRole('link', { name: number }).click();
    await journey.link('purchaseOrders:receive').click();
    const line = page.getByRole('group', { name: new RegExp(medicine.name) });
    await expect(journey.field('receipts:line.paid', line)).toHaveValue(outstanding);
    await journey.field('receipts:line.batch', line).fill(`B${unique()}`);
    await journey.field('receipts:line.expiry', line).fill(`11/${new Date().getFullYear() + 2}`);
    if (packs) await journey.field('receipts:line.paid', line).fill(packs);
    await journey.button('receipts:post.open').click();
    await journey.button('receipts:post.confirm', page.getByRole('dialog')).click();
    await expect(journey.text('receipts:messages.posted')).toBeVisible();
    await page.getByRole('article').getByRole('link', { name: number }).click();
    await expect(page.getByRole('main').getByText(journey.t(`purchaseOrders:statuses.${status}`), { exact: true }).first()).toBeVisible();
  }
  await expect(page.getByRole('table', { name: journey.t('purchaseOrders:receipts.title') }).locator('tbody tr')).toHaveCount(2);
  await expect(journey.link('purchaseOrders:receive')).toHaveCount(0);

  const stock = await api<{ items: { onHand: number }[] }>(keeper.token, 'GET', `/branches/${await branchId()}/inventory/stock?search=${encodeURIComponent(medicine.name)}`);
  expect(stock.items.map((s) => s.onHand)).toEqual([200]);
});
