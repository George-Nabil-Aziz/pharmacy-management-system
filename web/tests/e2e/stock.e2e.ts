import { api, branchId, expect, ownerToken, test, unique } from './pharmacy.ts';

/** A barcode with a correct check digit. */
function gtin(): string {
  const digits = `622${unique()}`;
  const sum = [...digits].reduce((total, digit, i) => total + Number(digit) * (i % 2 === 0 ? 1 : 3), 0);
  return `${digits}${(10 - (sum % 10)) % 10}`;
}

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
  expect(saved).toMatchObject({ packSize: 20, allowSplitPack: true, prescriptionClass: 'PrescriptionOnly', price: { packPrice: 130, baseUnitPrice: 6.5 } });

  await journey.menu('medicines').click();
  const search = page.getByRole('searchbox');
  const found = page.getByRole('table', { name: journey.t('catalog:title') }).getByRole('link', { name: journey.language === 'ar' ? arabic : name });
  for (const text of [`اوجمنتين اقراص ${number}`, second]) {
    await search.fill(text); // without the hamza, and the second barcode
    await expect(page).toHaveURL(new RegExp(`search=${encodeURIComponent(text).replaceAll('%20', '(\\+|%20)')}`));
    await expect(found).toBeVisible();
  }
  await found.click();
  await expect(page).toHaveURL(new RegExp(`${id}$`));
});

test('E2E-04 goods with two batches are received and are on the stock card', async ({ journey, page }) => {
  const owner = await ownerToken();
  const [supplier, name, barcode] = [`Supplier ${unique()}`, `Panadol ${unique()}`, gtin()];
  await api(owner, 'POST', '/suppliers', { nameEn: supplier });
  const { id: categoryId } = await api<{ id: string }>(owner, 'POST', '/catalog/categories', { nameEn: `Painkillers ${unique()}` });
  const { items: forms } = await api<{ items: { id: string }[] }>(owner, 'GET', '/catalog/dosage-forms');
  const medicine = await api<{ id: string }>(owner, 'POST', '/catalog/medicines', {
    tradeNameEn: name, categoryId, dosageFormId: forms[0].id, packSize: 24, baseUnitNameEn: 'tablet', allowSplitPack: true, price: { packPrice: 72 }, barcodes: [{ code: barcode, format: 'Gtin' }],
  });
  const keeper = await journey.user('INVENTORY');
  await journey.signIn(keeper.email);

  await journey.menu('goodsReceipts').click();
  await journey.link('receipts:new').click();
  await journey.field('receipts:supplier').fill(supplier);
  await page.getByRole('option', { name: supplier }).click();
  const year = new Date().getFullYear();
  const batches = [
    { batch: `A${unique()}`, expiry: `11/${year + 2}`, packs: '10' },
    { batch: `B${unique()}`, expiry: `03/${year + 3}`, packs: '5' },
  ];
  for (const [i, { batch, expiry, packs }] of batches.entries()) {
    await journey.field('receipts:scan').click();
    await page.keyboard.type(barcode); // a scanner types and presses Enter
    await page.keyboard.press('Enter');
    const line = page.getByRole('group', { name: new RegExp(name) }).nth(i);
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

  // The first release has no screen for the stock card.
  const inventory = `/branches/${await branchId()}/inventory`;
  const card = await api<{ items: { type: string; quantityDelta: number; balanceAfter: number }[] }>(keeper.token, 'GET', `${inventory}/medicines/${medicine.id}/stock-card`);
  expect(card.items.map((m) => [m.type, m.quantityDelta])).toEqual([['Receipt', 240], ['Receipt', 120]]);
  const stock = await api<{ items: { onHand: number }[] }>(keeper.token, 'GET', `${inventory}/stock?search=${encodeURIComponent(name)}`);
  expect(stock.items.map((s) => s.onHand)).toEqual([360]);
});
