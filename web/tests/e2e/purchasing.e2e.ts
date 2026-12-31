import { api, branchId, createMedicine, createSupplier, expect, ownerToken, test, unique } from './pharmacy.ts';

// US-03-17, US-03-18: the paper is the PDF of the browser, so its size and its pages are those of the printer
test('a storekeeper gives a medicine a barcode of the pharmacy and prints its shelf labels', async ({ journey, page }) => {
  const medicine = await createMedicine({ barcodes: [], tradeNameAr: 'دواء بلا باركود', strengthText: '500 mg' });
  const keeper = await journey.user('INVENTORY');
  await page.addInitScript({ content: 'window.print = () => {};' });
  await journey.signIn(keeper.email);
  await page.goto(`/catalog/medicines/${medicine.id}`);
  await journey.button('catalog:generateBarcode').click();
  await journey.button('catalog:generateBarcode', page.getByRole('dialog')).click();
  const code = page.getByRole('table', { name: journey.t('catalog:barcodes') }).getByText(/^20\d{11}$/);
  await expect(code).toBeVisible();
  const barcode = await code.innerText();

  await journey.link('catalog:shelfLabel').click();
  const copies = page.getByRole('row').filter({ hasText: medicine.name }).getByRole('textbox');
  await copies.fill('3');
  for (const [size, width, height] of [['38x25', 38, 25], ['50x30', 50, 30]] as const) {
    await journey.field('labels:size').selectOption(size);
    await journey.button('labels:show').click();
    const label = page.getByRole('region', { name: journey.t('labels:preview') }).locator('.label').first();
    await expect(label.getByRole('img', { name: `EAN-13 ${barcode}` })).toBeVisible();
    await expect(label).toContainText('دواء بلا باركود');
    // Nothing of a label is cut off.
    expect(await label.evaluate((e) => [e.scrollHeight <= e.clientHeight, e.scrollWidth <= e.clientWidth])).toEqual([true, true]);
    await page.getByRole('button', { name: journey.language === 'ar' ? 'طباعة 3 ملصقات' : 'Print 3 labels' }).click();
    const pdf = (await page.pdf({ preferCSSPageSize: true })).toString('latin1');
    await page.evaluate("void window.dispatchEvent(new Event('afterprint'))"); // the printer is done
    expect(pdf.match(/\/Type \/Page\b/g)).toHaveLength(3);
    const [, w, h] = /MediaBox \[0 0 ([\d.]+) ([\d.]+)\]/.exec(pdf)!.map((n) => (Number(n) * 25.4) / 72);
    expect(Math.abs(w - width)).toBeLessThan(0.3);
    expect(Math.abs(h - height)).toBeLessThan(0.3);
  }
});

// US-05-22, US-05-23, US-05-24
test('what is below its reorder level becomes a draft order, and the suppliers are compared', async ({ journey, page }) => {
  const token = await ownerToken();
  const branch = await branchId();
  const [medicine, cheap, dear] = [await createMedicine({ packSize: 10 }), await createSupplier(), await createSupplier()];
  const once = () => ({ 'Idempotency-Key': crypto.randomUUID() });
  const today = new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' });
  await api(token, 'PUT', `/branches/${branch}/inventory/reorder-settings/${medicine.id}`, { minQuantity: 60, maxQuantity: 120 });
  for (const [supplier, packs, cost] of [[cheap, 1, 90], [dear, 1, 100], [dear, 2, 120]] as const) {
    const lines = [{ medicineId: medicine.id, batchNumber: `B${unique()}`, expiryDate: `${new Date().getFullYear() + 2}-06-30`, paidPacks: packs, bonusPacks: 0, unitCostPerPack: cost, discountPercent: 0 }];
    const { id } = await api<{ id: string }>(token, 'POST', `/branches/${branch}/goods-receipts`, { supplierId: supplier.id, supplierDeliveryDate: today, lines });
    await api(token, 'POST', `/branches/${branch}/goods-receipts/${id}/post`, undefined, once());
  }
  const keeper = await journey.user('INVENTORY');
  await journey.signIn(keeper.email);

  await journey.menu('purchaseSuggestions').click();
  const row = page.getByRole('row').filter({ hasText: medicine.name });
  await expect(row).toContainText(dear.name); // who delivered last
  await expect(page.getByLabel(journey.t('purchasing:suggestions.packsOf', { name: medicine.name }))).toHaveValue('8'); // (120 - 40) / 10
  // Another journey may have left medicines below their level: only this one is ordered.
  for (const other of await page.getByRole('checkbox', { checked: true }).all()) if (!(await other.getAttribute('aria-label'))?.includes(medicine.name)) await other.uncheck();
  await page.getByLabel(journey.t('purchasing:suggestions.costOf', { name: medicine.name })).fill('95');
  await journey.button('purchasing:suggestions.create').click();
  await page.getByRole('status').getByRole('link').click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('-PO-');
  await expect(page.getByRole('main')).toContainText(/760[.٫]00/);

  await journey.menu('purchaseSuggestions').click();
  await expect(row).toContainText(journey.t('purchasing:suggestions.waiting', { packs: 8 }));
  await expect(row.getByRole('checkbox')).not.toBeChecked();

  await page.goto(`/catalog/medicines/${medicine.id}`);
  await page.getByRole('main').getByRole('link', { name: journey.t('catalog:supplierPrices') }).click();
  const prices = page.getByRole('table', { name: journey.t('purchasing:prices.title') }).locator('tbody tr');
  await expect(prices).toHaveCount(2);
  await expect(prices.first()).toContainText(cheap.name);
  await expect(prices.nth(1)).toContainText('113.33');

  await journey.menu('supplierPerformance').click();
  await expect(page.getByRole('row').filter({ hasText: dear.name })).toContainText('0%'); // nothing was sent back
});
