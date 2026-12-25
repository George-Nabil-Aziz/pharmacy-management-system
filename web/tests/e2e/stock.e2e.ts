import { api, branchId, createMedicine, createSupplier, expect, gtin, ownerToken, scan, test, unique } from './pharmacy.ts';

test('E2E-03 a pharmacist adds a medicine and finds it with another Arabic spelling', async ({ journey, page }) => {
  const category = `Antibiotics ${unique()}`;
  await api(await ownerToken(), 'POST', '/catalog/categories', { nameEn: category });
  const pharmacist = await journey.user('PHARMACIST');
  await journey.signIn(pharmacist.email);
  const number = unique();
  const [name, arabic] = [`Augmentin ${number}`, `أوجمنتين أقراص ${number}`];
  const [first, second] = [gtin(), gtin()];

  await journey.menu('medicines').click();
  await journey.link('catalog:new').click();
  await journey.field('catalog:tradeNameEn').fill(name);
  await journey.field('catalog:tradeNameAr').fill(arabic);
  await journey.field('catalog:category').selectOption({ label: category });
  await journey.field('catalog:dosageForm').selectOption({ index: 1 });
  await journey.field('catalog:packSize').fill('20');
  await journey.field('catalog:baseUnitNameEn').fill('tablet');
  await journey.field('catalog:baseUnitNameAr').fill('قرص');
  await journey.field('catalog:allowSplitPack').check();
  await journey.field('catalog:class').selectOption('PrescriptionOnly');
  await journey.field('catalog:packPriceInput').fill('130');
  await journey.field('catalog:barcodeInput').fill(first);
  await journey.button('catalog:create').click();
  await expect(journey.text('catalog:messages.created')).toBeVisible();

  await journey.button('catalog:addBarcode').click();
  const dialog = page.getByRole('dialog');
  await journey.field('catalog:barcode', dialog).fill(second);
  await dialog.locator('button[type=submit]').click();
  await expect(dialog).toBeHidden();
  const barcodes = page.getByRole('table', { name: journey.t('catalog:barcodes') });
  await expect(barcodes.getByText(first)).toBeVisible();
  await expect(barcodes.getByText(second)).toBeVisible();

  const id = page.url().split('/').pop()!;
  const saved = await api<Record<string, unknown>>(pharmacist.token, 'GET', `/catalog/medicines/${id}`);
  expect(saved).toMatchObject({ packSize: 20, allowSplitPack: true, prescriptionClass: 'PrescriptionOnly', price: { packPrice: 130, effectiveBaseUnitPrice: 6.5 } });

  await journey.menu('medicines').click();
  const search = page.getByRole('searchbox');
  const found = page.getByRole('table', { name: journey.t('catalog:title') }).getByRole('link', { name }); // the pharmacy shows the English name first, in both languages
  for (const text of [`اوجمنتين اقراص ${number}`, second]) {
    await search.fill(text); // without the hamza, and the second barcode
    await expect(page).toHaveURL(new RegExp(`search=${encodeURIComponent(text).replaceAll('%20', '(\\+|%20)')}`));
    await expect(found).toBeVisible();
  }
  await found.click();
  await expect(page).toHaveURL(new RegExp(`${id}$`));
});

test('E2E-04 goods with two batches are received and are on the stock card', async ({ journey, page }) => {
  const { name: supplier } = await createSupplier();
  const medicine = await createMedicine({ packSize: 24 });
  const keeper = await journey.user('INVENTORY');
  await journey.signIn(keeper.email);

  await journey.menu('goodsReceipts').click();
  await journey.link('receipts:new').click();
  await expect(page.getByRole('heading', { name: journey.t('receipts:new') })).toBeVisible(); // the list before it has a field for the supplier too
  await journey.field('receipts:supplier').fill(supplier);
  await page.getByRole('option', { name: supplier }).click();
  const year = new Date().getFullYear();
  const batches = [
    { batch: `A${unique()}`, expiry: `11/${year + 2}`, packs: '10' },
    { batch: `B${unique()}`, expiry: `03/${year + 3}`, packs: '5' },
  ];
  for (const [i, { batch, expiry, packs }] of batches.entries()) {
    await journey.field('receipts:scan').click();
    await scan(page, medicine.barcode);
    const line = page.getByRole('group', { name: new RegExp(medicine.name) }).nth(i);
    await expect(journey.field('receipts:line.batch', line)).toBeFocused();
    for (const text of [batch, expiry, packs, '0', '50']) {
      await page.keyboard.press('ControlOrMeta+a');
      await page.keyboard.type(text);
      await page.keyboard.press('Enter');
    }
    await expect(journey.field('receipts:scan')).toBeFocused();
  }
  await journey.button('receipts:post.open').click();
  await journey.button('receipts:post.confirm', page.getByRole('dialog')).click();
  await expect(journey.text('receipts:messages.posted')).toBeVisible();
  for (const { batch } of batches) await expect(page.getByText(batch).first()).toBeVisible();

  await journey.menu('stockLevels').click();
  await journey.field('stock:search').fill(medicine.name);
  await page.getByRole('table').getByRole('link', { name: medicine.name }).click();
  const rows = page.getByRole('table', { name: journey.t('stock:card.title') }).locator('tbody tr');
  await expect(rows).toHaveCount(2);
  for (const [i, units] of ['+240', '+120'].entries()) {
    await expect(rows.nth(i)).toContainText(journey.t('stock:types.Receipt'));
    await expect(rows.nth(i)).toContainText(units);
    await expect(rows.nth(i)).toContainText(batches[i].batch);
  }

  const inventory = `/branches/${await branchId()}/inventory`;
  const card = await api<{ items: { type: string; quantityDelta: number; balanceAfter: number }[] }>(keeper.token, 'GET', `${inventory}/medicines/${medicine.id}/stock-card`);
  expect(card.items.map((m) => [m.type, m.quantityDelta])).toEqual([['Receipt', 240], ['Receipt', 120]]);
  const stock = await api<{ items: { onHand: number }[] }>(keeper.token, 'GET', `${inventory}/stock?search=${encodeURIComponent(medicine.name)}`);
  expect(stock.items.map((s) => s.onHand)).toEqual([360]);
});
