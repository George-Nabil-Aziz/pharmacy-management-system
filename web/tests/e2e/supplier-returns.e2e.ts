import { api, branchId, createMedicine, createSupplier, expect, ownerToken, scan, test, unique } from './pharmacy.ts';

test('E2E-23 goods are reserved for a supplier, cannot be sold, and leave with a paper to sign', async ({ journey, page }) => {
  const token = await ownerToken();
  const branch = await branchId();
  const supplier = await createSupplier();
  const medicine = await createMedicine({ packSize: 20 });
  const once = () => ({ 'Idempotency-Key': crypto.randomUUID() });
  const receipts = `/branches/${branch}/goods-receipts`;
  const year = new Date().getFullYear();
  const [first, second] = [`A${unique()}`, `B${unique()}`];
  const line = { medicineId: medicine.id, paidPacks: 1, bonusPacks: 0, unitCostPerPack: 100, discountPercent: 0 };
  const receipt = await api<{ id: string }>(token, 'POST', receipts, {
    supplierId: supplier.id, supplierDeliveryDate: new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }),
    lines: [{ ...line, batchNumber: first, expiryDate: `06/${year + 2}` }, { ...line, batchNumber: second, expiryDate: `06/${year + 3}` }],
  });
  await api(token, 'POST', `${receipts}/${receipt.id}/post`, undefined, once());
  const sellable = async () => (await api<{ items: { onHand: number; reserved: number; sellable: number }[] }>(token, 'GET', `/branches/${branch}/inventory/stock?search=${encodeURIComponent(medicine.name)}`)).items[0];

  // The storekeeper prepares the return.
  await journey.signIn((await journey.user('INVENTORY')).email);
  await journey.menu('supplierReturns').click();
  await journey.link('supplierReturns:new').click();
  await expect(page.getByRole('heading', { name: journey.t('supplierReturns:new') })).toBeVisible();
  await journey.field('supplierReturns:supplier').fill(supplier.name);
  await page.getByRole('option', { name: supplier.name }).click();
  await journey.field('supplierReturns:reason').selectOption('Overstock');
  await journey.field('supplierReturns:scan').click();
  await scan(page, medicine.barcode);
  await expect(journey.field('supplierReturns:units')).toBeFocused();
  await page.keyboard.type('25');
  await page.keyboard.press('Enter');
  await journey.button('supplierReturns:save').click();
  await expect(journey.text('supplierReturns:messages.saved')).toBeVisible();
  await expect(page.getByText(`${first}: 20`)).toContainText(`${second}: 5`);
  await expect(journey.button('supplierReturns:post.open')).toBeHidden();
  expect(await sellable()).toMatchObject({ onHand: 40, reserved: 25, sellable: 15 });
  const address = page.url();
  await journey.button('navigation:signOut').click();

  // The manager posts it.
  await journey.signIn((await journey.user('MANAGER')).email);
  await page.goto(address);
  await journey.button('supplierReturns:post.open').click();
  await journey.button('supplierReturns:post.confirm', page.getByRole('dialog')).click();
  await expect(journey.text('supplierReturns:messages.posted')).toBeVisible();
  const rows = page.getByRole('table', { name: journey.t('supplierReturns:lines') }).locator('tbody tr');
  await expect(rows).toHaveCount(2);
  await expect(rows.nth(0)).toContainText(first);
  await expect(rows.nth(1)).toContainText(second);
  await page.emulateMedia({ media: 'print' });
  await page.evaluate(() => (document.documentElement.dataset.paper = 'A4'));
  await expect(journey.text('supplierReturns:sign.received')).toBeVisible();
  await page.evaluate(() => delete document.documentElement.dataset.paper);
  await page.emulateMedia({ media: 'screen' });

  expect(await sellable()).toMatchObject({ onHand: 15, reserved: 0, sellable: 15 });
  const id = address.split('/').pop()!;
  const posted = await api<{ status: string; totalValue: number; number: string }>(token, 'GET', `/branches/${branch}/supplier-returns/${id}`);
  expect(posted).toMatchObject({ status: 'Posted', totalValue: 125 });
  expect(posted.number).toMatch(/-SRT-\d{4}-\d{6}$/);
});
