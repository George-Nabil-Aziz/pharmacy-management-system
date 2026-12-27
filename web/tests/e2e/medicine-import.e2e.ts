import { expect, figure, medicine, ok, stock, test, type Medicine } from './counter.ts';
import { gtin, ownerToken, unique } from './pharmacy.ts';

// US-03-14-AC1, US-03-14-AC2, US-03-14-AC3, US-03-15-AC1, US-03-15-AC2, US-03-15-AC3, US-04-10-AC1, FR-03-028
test('E2E-27 a new pharmacy imports its medicines, then their first stock, and finds one at the point of sale', async ({ journey, page, counter }) => {
  const number = unique();
  const [first, second] = [gtin(), gtin()];
  const names = { tablets: `Kapsofen ${number}`, syrup: `Syrup ${number}`, category: `Shelf ${number}` };
  const existing = await medicine({ packPrice: 50 });
  const owner = await journey.user('OWNER');
  await page.setViewportSize({ width: 375, height: 812 });
  await journey.signIn(owner.email);

  await page.goto('/catalog/medicines');
  await journey.link('catalog:import').click();
  const template = page.waitForEvent('download');
  await journey.button('medicineImport:file.template').click();
  expect((await template).suggestedFilename()).toBe('medicines.csv');

  const columns = 'barcodes,tradeNameEn,tradeNameAr,category,dosageForm,packSize,baseUnitNameEn,sellingPrice,allowSplitPack,prescriptionClass';
  const rows = page.getByRole('table', { name: journey.t('medicineImport:rows.title') });
  /** Another import (the same journey in the other language) may be running, and then the page says so. */
  const choose = async (lines: string[]) => {
    await expect(async () => {
      const chooser = page.waitForEvent('filechooser', { timeout: 3000 });
      await page.locator('label', { has: page.locator('input[type=file]:enabled') }).click({ timeout: 3000 });
      const answer = page.waitForResponse((r) => r.url().endsWith('/catalog/imports'), { timeout: 5000 });
      await (await chooser).setFiles({ name: 'medicines.csv', mimeType: 'text/csv', buffer: Buffer.from(['\uFEFF' + columns, ...lines].join('\r\n')) });
      expect((await answer).status()).toBe(202);
    }).toPass({ timeout: 30_000 });
    await expect(rows).toBeVisible();
  };

  // What Excel does to a barcode and a price, a category that is not there yet, and a price that rises by half.
  const good = `${first},${names.tablets},كَبسوفين أقراص ${number},${names.category},Tablet,20,tablet,90.50,TRUE,OTC`;
  await choose([good, `6.22116E+12,${names.syrup},شراب ${number},${names.category},Syrup,1,bottle,"55,5",FALSE,OTC`, `${existing.barcode},,,,,,,75,,`]);
  await expect(rows.getByRole('row').filter({ hasText: journey.t('errors:CATALOG.IMPORT_BARCODE_SHORTENED') })).toContainText(journey.t('errors:CATALOG.IMPORT_NUMBER_INVALID'));
  await expect(rows.getByRole('row').filter({ hasText: existing.name })).toContainText(journey.t('medicineImport:problems.largePrice'));
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth + 1), 'fits a phone').toBe(true);

  await journey.field('medicineImport:options.createMissingReferenceData').check();
  await journey.field('medicineImport:options.confirmLargePriceChanges').check();
  const correct = [good, `${second},${names.syrup},شراب ${number},${names.category},Syrup,1,bottle,55.5,FALSE,OTC`, `${existing.barcode},,,,,,,75,,`];
  await choose(correct);
  await expect(journey.text('medicineImport:newNames.title', { total: 1 })).toBeVisible();
  await page.getByRole('button', { name: journey.t('medicineImport:import.all', { total: 3 }), exact: true }).click();
  await expect(async () => {
    await journey.button('medicineImport:import.confirm', page.getByRole('dialog')).click({ timeout: 3000 });
    await expect(journey.text('medicineImport:done', { create: 2, update: 1, unchanged: 0 })).toBeVisible({ timeout: 5000 });
  }).toPass({ timeout: 30_000 });
  await choose(correct);
  await expect(journey.text('medicineImport:preview.nothingToDo')).toBeVisible();

  const imported = async (barcode: string, name: string): Promise<Medicine> => ({ id: (await ok<{ id: string }>(await ownerToken(), 'GET', `!/catalog/medicines/by-barcode/${barcode}`)).id, name, arabicName: '', barcode });
  const [tablets, syrup] = [await imported(first, names.tablets), await imported(second, names.syrup)];
  expect(await stock(tablets)).toEqual({});

  // Their first stock, from the second file.
  await page.setViewportSize({ width: 1280, height: 800 });
  await journey.menu('openingBalances').click();
  await journey.link('stockDocuments:import.title').click();
  const chooser = page.waitForEvent('filechooser');
  await page.getByText(journey.t('stockDocuments:import.choose'), { exact: true }).click();
  const year = new Date().getFullYear() + 2;
  await (await chooser).setFiles({ name: 'stock.csv', mimeType: 'text/csv', buffer: Buffer.from(`medicineCode,batchNumber,expiry,unitCost,quantity,unit\r\n${first},K1,03/${year},2.5,3,pack\r\n${second},S1,04/${year},30,8,base`) });
  await expect(journey.text('stockDocuments:messages.imported', { rows: 2, lines: 2, merged: 0 })).toBeVisible();
  await journey.button('stockDocuments:openingBalances.submit').click();
  await journey.button('stockDocuments:openingBalances.confirm', page.getByRole('dialog')).click();
  await expect(page.getByRole('heading', { name: /^CAI01-OPB-\d{4}-\d{6}$/ })).toBeVisible();
  expect([await stock(tablets), await stock(syrup)]).toEqual([{ K1: 60 }, { S1: 8 }]);

  // A cashier finds it with another Arabic spelling, and with the scanner.
  const cashier = await journey.user('CASHIER');
  await journey.button('navigation:signOut').click();
  await journey.signIn(cashier.email);
  await journey.menu('pos').click();
  await journey.field('cash:openingFloatInput').fill('500');
  await journey.button('cash:open').click();
  await counter.search().fill(`كبسوفين اقراص ${number}`);
  await expect(page.getByRole('option').filter({ hasText: names.tablets })).toBeVisible();
  await counter.search().fill('');
  await counter.scan(syrup);
  await expect(counter.lines(syrup)).toBeVisible();
  await expect(counter.totals()).toContainText(figure('55.50'));
});
