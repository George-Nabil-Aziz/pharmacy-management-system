import { openDrawer, sell } from './counter.ts';
import { api, branchId, createMedicine, expect, ownerToken, scan, test, unique, type Medicine } from './pharmacy.ts';

const once = () => ({ 'Idempotency-Key': crypto.randomUUID() });
const expiry = `${new Date().getFullYear() + 2}-06-30`;

/** Stock that was there before the system, without a supplier. */
async function stocked(medicine: Medicine, batchNumber: string, units: number): Promise<void> {
  const token = await ownerToken();
  const balances = `/branches/${await branchId()}/inventory/opening-balances`;
  const { id } = await api<{ id: string }>(token, 'POST', balances, { lines: [{ medicineId: medicine.id, batchNumber, expiry, unitCost: 2, units }] });
  await api(token, 'POST', `${balances}/${id}/post`, undefined, once());
}

interface Batch {
  id: string;
  batchNumber: string;
  onHand: number;
  status: string;
}
const batchesOf = async (medicine: Medicine) => (await api<{ items: Batch[] }>(await ownerToken(), 'GET', `/branches/${await branchId()}/inventory/batches?medicineId=${medicine.id}`)).items;

test('E2E-22 the shelves are counted during sales, one line is counted again, and another person corrects the stock', async ({ journey, page }) => {
  const [medicine, branch] = [await createMedicine({ packSize: 20, prescriptionClass: 'OTC' }), await branchId()];
  const [first, second, found] = [`A${unique()}`, `B${unique()}`, `Z${unique()}`];
  await stocked(medicine, first, 1207);
  await stocked(medicine, second, 40);
  const table = page.getByRole('table', { name: journey.t('stocktakes:lines') });
  const units = (batch: string) => page.getByLabel(journey.t('stocktakes:countOf', { name: `${medicine.name} ${batch}` }), { exact: true });
  const dialog = page.getByRole('dialog');

  // The storekeeper counts without seeing what the system has.
  await journey.signIn((await journey.user('INVENTORY')).email);
  await journey.menu('stocktakes').click();
  await journey.link('stocktakes:new').click();
  await journey.field('stocktakes:addMedicine').click();
  await scan(page, medicine.barcode);
  await expect(page.getByRole('listitem').filter({ hasText: medicine.name })).toBeVisible();
  await journey.button('stocktakes:create').click();
  await journey.button('stocktakes:start.open').click();
  await journey.button('stocktakes:start.confirm', dialog).click();
  await expect(journey.text('stocktakes:messages.start')).toBeVisible();
  await expect(table.locator('tbody tr')).toHaveCount(2);
  await expect(page.getByText(/1[,٬]?207/)).toBeHidden();

  // The scanner finds the medicine; the keyboard does the rest.
  await journey.field('stocktakes:search').click();
  await scan(page, medicine.barcode);
  await expect(units(first)).toBeFocused();
  await page.keyboard.type('1200');
  await page.keyboard.press('Enter');
  await expect(units(second)).toBeFocused();
  await page.keyboard.type('10');
  await page.keyboard.press('Enter');
  await expect(page.getByText(journey.t('stocktakes:progressOf', { done: 2, total: 2, excluded: 0 }))).toBeVisible();

  await journey.button('stocktakes:found.open').click();
  await journey.field('stocktakes:medicine', dialog).click();
  await scan(page, medicine.barcode);
  await expect(journey.field('stocktakes:medicine', dialog)).toHaveValue(new RegExp(medicine.name));
  await journey.field('stocktakes:batch', dialog).fill(found);
  await journey.field('stocktakes:expiry', dialog).fill(`06/${new Date().getFullYear() + 2}`);
  await journey.field('stocktakes:units', dialog).fill('5');
  await journey.button('stocktakes:found.confirm', dialog).click();
  await expect(table.locator('tbody tr')).toHaveCount(3);

  await journey.button('stocktakes:submit.open').click();
  await journey.button('stocktakes:submit.confirm', dialog).click();
  await expect(journey.text('stocktakes:messages.submit')).toBeVisible();
  await expect(journey.button('stocktakes:approve.open')).toBeHidden();
  const address = page.url();
  await journey.button('navigation:signOut').click();

  // The manager sees the differences and wants the large one counted again.
  const manager = await journey.user('MANAGER');
  await journey.signIn(manager.email);
  await page.goto(address);
  await expect(table.locator('tbody tr', { hasText: second })).toContainText('-30');
  await page.getByLabel(journey.t('stocktakes:recount.chooseOne', { name: `${medicine.name} ${second}` })).check();
  await page.getByRole('button', { name: journey.t('stocktakes:recount.open', { count: 1 }), exact: true }).click();
  await journey.field('common:reason', dialog).fill('Variance above 20 units, look behind the shelf');
  await journey.button('stocktakes:recount.confirm', dialog).click();
  await expect(journey.text('stocktakes:messages.return')).toBeVisible();
  await expect(units(first)).toBeHidden(); // only the returned line is open

  // The pharmacy sells meanwhile: one pack of the batch that was counted already.
  const cashier = await journey.user('CASHIER');
  await sell(cashier, await openDrawer(cashier), 100, [{ medicineId: medicine.id, quantity: 1, unit: 'Pack' }]);

  // Somebody else counts it and submits again.
  const keeper = await journey.user('INVENTORY');
  const path = `/branches/${branch}/inventory/stocktakes/${address.split('/').pop()}`;
  const { items } = await api<{ items: { id: string; isOpen: boolean }[] }>(keeper.token, 'GET', `${path}/lines?state=Returned`);
  expect(items).toHaveLength(1);
  await api(keeper.token, 'PUT', `${path}/lines/${items[0].id}`, { countedQuantity: 40 });
  const { etag } = await api<{ etag: string }>(keeper.token, 'GET', path);
  await api(keeper.token, 'POST', `${path}/submit`, undefined, { 'If-Match': etag });

  await page.reload();
  await page.getByRole('button', { name: journey.t('stocktakes:cost.title', { name: `${medicine.name} ${found}` }), exact: true }).click();
  await journey.field('stocktakes:unitCost', dialog).fill('1.5');
  await journey.button('common:save', dialog).click();
  await expect(dialog).toBeHidden();
  await journey.button('stocktakes:approve.open').click();
  await journey.button('stocktakes:approve.confirm', dialog).click();
  await expect(journey.text('stocktakes:messages.approve')).toBeVisible();

  expect(Object.fromEntries((await batchesOf(medicine)).map((b) => [b.batchNumber, b.onHand]))).toEqual({ [first]: 1180, [second]: 40, [found]: 5 });
});

test('E2E-28 a pharmacist blocks a batch, and the owner recalls its number', async ({ journey, page }) => {
  const [medicine, branch] = [await createMedicine({ packSize: 20 }), await branchId()];
  const number = `L${unique()}`;
  await stocked(medicine, number, 60);
  const [batch] = await batchesOf(medicine);
  const dialog = page.getByRole('dialog');

  await journey.signIn((await journey.user('PHARMACIST')).email);
  await page.goto(`/b/${branch}/stock/batches/${batch.id}`);
  await journey.button('stock:quarantine.open').click();
  await journey.field('common:reason', dialog).fill('Supplier quality notice, cloudy suspension');
  await journey.button('stock:quarantine.confirm', dialog).click();
  await expect(page.getByText('Supplier quality notice, cloudy suspension')).toBeVisible();
  expect(await batchesOf(medicine)).toMatchObject([{ status: 'Quarantined', onHand: 60 }]);
  await expect(journey.button('stock:quarantine.recall')).toBeHidden(); // only for all branches

  await journey.button('stock:quarantine.release').click();
  await journey.field('common:reason', dialog).fill('The laboratory found nothing wrong');
  await journey.button('stock:quarantine.release', dialog).click();
  await expect(journey.button('stock:quarantine.open')).toBeVisible();
  await journey.button('navigation:signOut').click();

  await journey.signIn((await journey.user('OWNER')).email);
  await page.goto(`/b/${branch}/stock/batches/${batch.id}`);
  await journey.button('stock:quarantine.recall').click();
  await journey.field('common:reason', dialog).fill('Letter of the health authority');
  await journey.field('stock:quarantine.reference', dialog).fill('RC-2026-14');
  await journey.button('stock:quarantine.recallConfirm', dialog).click();
  await expect(dialog.getByRole('table', { name: journey.t('stock:quarantine.recalledBatches') }).locator('tbody tr')).toHaveCount(1);
  await journey.button('common:close', dialog).click();
  await expect(page.getByText('RC-2026-14')).toBeVisible();

  // The number cannot come in again with a delivery.
  const token = await ownerToken();
  const { id: supplierId } = await api<{ id: string }>(token, 'POST', '/suppliers', { nameEn: `Supplier ${unique()}` });
  const receipts = `/branches/${branch}/goods-receipts`;
  const receipt = await api<{ id: string }>(token, 'POST', receipts, {
    supplierId, supplierDeliveryDate: new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }),
    lines: [{ medicineId: medicine.id, batchNumber: number, expiryDate: expiry, paidPacks: 1, bonusPacks: 0, unitCostPerPack: 60, discountPercent: 0 }],
  });
  await expect(api(token, 'POST', `${receipts}/${receipt.id}/post`, undefined, once())).rejects.toThrow('PROCUREMENT.BATCH_QUARANTINED');
});
