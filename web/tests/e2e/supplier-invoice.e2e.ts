import { api, branchId, createMedicine, createSupplier, expect, ownerToken, test, unique } from './pharmacy.ts';

// US-05-13, US-05-14, US-05-15, US-05-07-AC3
test('an accountant enters the invoice of a delivery, the manager accepts its higher price, and it is cancelled again', async ({ journey, page }) => {
  const [token, branch, supplier, medicine] = [await ownerToken(), await branchId(), await createSupplier(), await createMedicine()];
  const receipts = `/branches/${branch}/goods-receipts`;
  const today = new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' });
  const line = { medicineId: medicine.id, batchNumber: `B${unique()}`, expiryDate: `${new Date().getFullYear() + 2}-06-30`, paidPacks: 5, unitCostPerPack: 50 };
  const receipt = await api<{ id: string }>(token, 'POST', receipts, { supplierId: supplier.id, supplierDeliveryDate: today, lines: [line] });
  await api(token, 'POST', `${receipts}/${receipt.id}/post`, undefined, { 'Idempotency-Key': crypto.randomUUID() });
  const readReceipt = () => api<{ number: string; invoicingStatus: string }>(token, 'GET', `${receipts}/${receipt.id}`);
  const { number } = await readReceipt();
  const { items } = await api<{ items: { taxRate: number }[] }>(token, 'GET', `/branches/${branch}/suppliers/${supplier.id}/uninvoiced-receipt-lines`);
  const total = 3 * 60 * (1 + items[0].taxRate / 100);
  const [accountant, manager] = [await journey.user('ACCOUNTANT'), await journey.user('MANAGER')];
  const paper = `S-${unique()}`;

  await journey.signIn(accountant.email);
  await journey.menu('goodsReceipts').click();
  await page.getByRole('link', { name: number }).click();
  await journey.link('supplierInvoices:invoiceReceipt').click();
  await journey.field('supplierInvoices:supplierNumber').fill(paper);
  await journey.field('supplierInvoices:statedTotal').fill(total.toFixed(2));
  await journey.field('supplierInvoices:line.packs').fill('3');
  await journey.field('supplierInvoices:line.cost').fill('60'); // received at 50
  await journey.button('supplierInvoices:post.open').click();
  await expect(page.getByRole('dialog').getByText(journey.t('supplierInvoices:post.notPermitted'))).toBeVisible();
  await journey.button('common:close', page.getByRole('dialog')).click();
  await journey.button('navigation:signOut').click();

  await journey.signIn(manager.email);
  await journey.menu('supplierInvoices').click();
  await page.getByRole('link', { name: paper }).click();
  await journey.button('supplierInvoices:post.open').click();
  const dialog = page.getByRole('dialog');
  await journey.field('supplierInvoices:post.reason', dialog).fill('The supplier raised the price');
  await journey.button('supplierInvoices:post.confirm', dialog).click();
  await expect(journey.text('supplierInvoices:messages.posted')).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: /-SINV-/ })).toBeVisible();
  const id = page.url().split('/').pop()!;
  const invoice = `/branches/${branch}/supplier-invoices/${id}`;
  expect(await api(manager.token, 'GET', invoice)).toMatchObject({ status: 'Posted', hasVariance: true, totalAmount: total, outstandingAmount: total });
  expect((await readReceipt()).invoicingStatus).toBe('PartiallyInvoiced');

  // From the invoice to its receipt, which cannot be reversed now, and back.
  await page.getByRole('link', { name: number }).click();
  await journey.button('receipts:reverse.open').click();
  await journey.field('common:reason', dialog).fill('The delivery was entered twice');
  await journey.button('receipts:reverse.open', dialog).click();
  await expect(dialog.getByText(journey.t('errors:PROCUREMENT.RECEIPT_INVOICED'))).toBeVisible();
  await journey.button('common:cancel', dialog).click();
  await journey.button('common:unsaved.discard').click(); // the reason was typed for nothing
  await page.getByRole('link', { name: paper }).click();
  await journey.button('supplierInvoices:cancel.posted').click();
  await journey.field('common:reason', dialog).fill('Entered for the wrong delivery');
  await journey.button('supplierInvoices:cancel.posted', dialog).click();
  await expect(journey.text('supplierInvoices:messages.cancelled')).toBeVisible();
  expect(await api(manager.token, 'GET', invoice)).toMatchObject({ status: 'Cancelled', outstandingAmount: 0 });
  expect((await readReceipt()).invoicingStatus).toBe('NotInvoiced');
});
