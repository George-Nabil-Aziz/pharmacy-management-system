import { auditOf, expect, medicine, movements, send, stock, test, type Counter, type Medicine } from './counter.ts';
import { ownerToken, scan, unique, type Journey } from './pharmacy.ts';

// The approval threshold of a new pharmacy is 1,000.00.

interface Line {
  units: number;
  action: 'Decrease' | 'Increase';
  reason: string;
}

const documentId = ({ page }: Journey) => page.url().split('/').pop()!;

/** Fills in an adjustment of one batch and submits it, as somebody does who has the pack in the hand. */
async function submitAdjustment(journey: Journey, m: Medicine, batch: string, line: Line): Promise<string> {
  const { page } = journey;
  await journey.menu('stockAdjustments').click();
  await journey.link('stockDocuments:adjustments.new').click();
  await journey.field('stockDocuments:scan').click();
  await scan(page, m.barcode);
  await page.getByRole('listitem').filter({ hasText: batch }).getByRole('button').click();
  const row = page.getByRole('group', { name: new RegExp(m.name) });
  await journey.field('stockDocuments:line.action', row).selectOption(line.action);
  await journey.field('stockDocuments:line.units', row).fill(String(line.units));
  await journey.field('common:reason', row).selectOption(line.reason);
  await journey.button('stockDocuments:adjustments.submit').click();
  await journey.button('stockDocuments:adjustments.confirm', page.getByRole('dialog')).click();
  await expect(page.getByRole('heading', { name: /^CAI01-ADJ-\d{4}-\d{6}$/ })).toBeVisible();
  return documentId(journey);
}

async function openPending({ journey, page }: Counter, number: string): Promise<void> {
  await journey.menu('stockAdjustments').click();
  await journey.field('common:status').selectOption('PendingApproval');
  await page.getByRole('link', { name: number }).click();
  await expect(page.getByRole('heading', { name: number })).toBeVisible();
}

// US-04-11-AC1, US-04-11-AC2, US-04-12-AC1, US-04-12-AC2, US-04-12-AC3, US-04-12-AC6
test('E2E-13 an adjustment above the threshold changes stock only when another person approves it', async ({ journey, page, colleague }) => {
  const m = await medicine({ batches: [{ number: 'A1', expires: 300, units: 200, cost: 12.5 }] });
  const [keeper, manager] = [await journey.user('INVENTORY'), await journey.user('MANAGER')];
  await journey.signIn(keeper.email);

  // 80 units are worth exactly 1,000.00, which still needs nobody else.
  const small = await submitAdjustment(journey, m, 'A1', { units: 80, action: 'Decrease', reason: 'CountCorrection' });
  await expect(journey.text('stockDocuments:messages.Posted')).toBeVisible();
  expect(await stock(m)).toEqual({ A1: 120 });
  expect(await auditOf(small)).toContain('INVENTORY.ADJUSTMENT_POSTED');

  const large = await submitAdjustment(journey, m, 'A1', { units: 81, action: 'Decrease', reason: 'TheftOrLoss' });
  await expect(journey.text('stockDocuments:waiting')).toBeVisible();
  await expect(journey.button('stockDocuments:approve.open')).toHaveCount(0);
  const number = (await page.getByRole('heading', { level: 1 }).innerText()).trim();
  expect(await stock(m)).toEqual({ A1: 120 });
  const byKeeper = await send(keeper.token, 'POST', `/inventory/adjustments/${large}/approve`);
  expect([byKeeper.status, byKeeper.code]).toEqual([403, 'IDENTITY.PERMISSION_DENIED']);

  // The manager may approve, but not what the manager submitted.
  const other = await colleague();
  await other.journey.signIn(manager.email);
  const own = await submitAdjustment(other.journey, m, 'A1', { units: 100, action: 'Increase', reason: 'FoundStock' });
  await expect(other.journey.text('stockDocuments:ownDocument')).toBeVisible();
  await expect(other.journey.button('stockDocuments:approve.open')).toHaveCount(0);
  const self = await send(manager.token, 'POST', `/inventory/adjustments/${own}/approve`);
  expect([self.status, self.code]).toEqual([403, 'INVENTORY.SELF_APPROVAL_NOT_ALLOWED']);

  await openPending(other, number);
  await other.journey.button('stockDocuments:approve.open').click();
  await other.journey.button('stockDocuments:approve.confirm', other.dialog()).click();
  await expect(other.journey.text('stockDocuments:messages.approved')).toBeVisible();
  expect(await stock(m)).toEqual({ A1: 39 });
  const written = (await movements(m)).filter((x) => x.sourceDocumentId === large);
  expect(written.map((x) => [x.type, x.batchNumber, x.quantityDelta, x.unitCost])).toEqual([['AdjustmentDecrease', 'A1', -81, 12.5]]);
  expect(await auditOf(large)).toEqual(expect.arrayContaining(['INVENTORY.ADJUSTMENT_SUBMITTED', 'INVENTORY.ADJUSTMENT_APPROVED']));

  // A second one is rejected, and stock stays as it is.
  const refused = await submitAdjustment(journey, m, 'A1', { units: 100, action: 'Increase', reason: 'FoundStock' });
  await openPending(other, (await page.getByRole('heading', { level: 1 }).innerText()).trim());
  await other.journey.button('stockDocuments:reject.open').click();
  await other.journey.field('common:reason', other.dialog()).fill('Recount shelf 4 first');
  await other.journey.button('stockDocuments:reject.open', other.dialog()).click();
  await expect(other.journey.text('stockDocuments:messages.rejected')).toBeVisible();
  await expect(other.page.getByText('Recount shelf 4 first')).toBeVisible();
  expect(await stock(m)).toEqual({ A1: 39 });
  expect((await send<{ status: string }>(await ownerToken(), 'GET', `/inventory/adjustments/${refused}`)).body.status).toBe('Rejected');
});

// US-04-09-AC1, US-04-09-AC2, US-04-10-AC1, US-04-10-AC2, US-04-10-AC4
test('the first stock is typed or imported from a file, and posted', async ({ journey, page }) => {
  const [typed, imported] = [await medicine(), await medicine({ packSize: 20 })];
  const owner = await journey.user('OWNER');
  const year = new Date().getFullYear() + 2;
  await journey.signIn(owner.email);
  const post = async () => {
    await journey.button('stockDocuments:openingBalances.submit').click();
    await journey.button('stockDocuments:openingBalances.confirm', page.getByRole('dialog')).click();
    await expect(page.getByRole('heading', { name: /^CAI01-OPB-\d{4}-\d{6}$/ })).toBeVisible();
  };

  await journey.menu('openingBalances').click();
  await journey.link('stockDocuments:openingBalances.new').click();
  await journey.field('stockDocuments:scan').click();
  await scan(page, typed.barcode);
  await expect(journey.field('stockDocuments:line.batch')).toBeFocused();
  for (const text of ['b7', `05${year}`, '5', '3', '4.25']) {
    await page.keyboard.type(text);
    await page.keyboard.press('Enter');
  }
  await post();
  expect(await stock(typed)).toEqual({ B7: 53 });

  const file = async (rows: string[]) => {
    const chooser = page.waitForEvent('filechooser');
    await page.getByText(journey.t('stockDocuments:import.choose'), { exact: true }).click();
    await (await chooser).setFiles({ name: 'stock.csv', mimeType: 'text/csv', buffer: Buffer.from(['medicineCode,batchNumber,expiry,unitCost,quantity,unit', ...rows].join('\r\n')) });
  };
  await journey.menu('openingBalances').click();
  await journey.link('stockDocuments:import.title').click();
  const good = `${imported.barcode},C1,03/${year},2.5,2,pack`;
  await file([good, `999${unique()},C2,03/${year},2.5,2,pack`, `${imported.barcode},C3,${year}-02-30,2.5,2,pack`, `${imported.barcode},C4,03/${year},2,50,2,pack`]);
  const errors = page.getByRole('table', { name: journey.t('stockDocuments:import.errors') });
  await expect(errors.getByRole('row').filter({ hasText: journey.t('stockDocuments:import.problems.noMedicine') })).toContainText('3');
  await expect(errors.getByRole('row').filter({ hasText: journey.t('errors:INVENTORY.EXPIRY_DATE_INVALID') })).toContainText('4');
  await expect(errors.getByRole('row').filter({ hasText: journey.t('errors:INVENTORY.IMPORT_COLUMN_COUNT') })).toContainText('5');
  await file([good, `${imported.barcode},c1,03/${year},2.5,5,base`]);
  await expect(journey.text('stockDocuments:messages.imported', { rows: 2, lines: 1, merged: 1 })).toBeVisible();
  await post();
  expect(await stock(imported)).toEqual({ C1: 45 });
});

// US-04-13-AC1, US-04-13-AC3
test('expired stock is prefilled and damaged stock is written off', async ({ journey, page }) => {
  const m = await medicine({ batches: [{ number: 'OLD1', expires: -3000, units: 6, cost: 1 }, { number: 'NEW1', expires: 300, units: 30, cost: 8 }] });
  const keeper = await journey.user('INVENTORY');
  await journey.signIn(keeper.email);

  await journey.menu('writeOffs').click();
  await journey.button('stockDocuments:prefill').click();
  await expect(journey.text('stockDocuments:messages.prefilled')).toBeVisible();
  // The draft has the expired stock of the other journeys too, so it is not submitted.
  await expect(journey.field('stockDocuments:line.units', page.getByRole('group', { name: new RegExp(`${m.name}.*OLD1`) }))).toHaveValue('6');

  await journey.menu('writeOffs').click();
  await journey.link('stockDocuments:writeOffs.new').click();
  await journey.field('stockDocuments:scan').click();
  await scan(page, m.barcode);
  await page.getByRole('listitem').filter({ hasText: 'NEW1' }).getByRole('button').click();
  const row = page.getByRole('group', { name: new RegExp(m.name) });
  await journey.field('stockDocuments:line.units', row).fill('5');
  await journey.field('stockDocuments:line.note', row).fill('Broken vials during delivery');
  await journey.button('stockDocuments:writeOffs.submit').click();
  await journey.button('stockDocuments:writeOffs.confirm', page.getByRole('dialog')).click();
  await expect(page.getByRole('heading', { name: /^CAI01-WOF-\d{4}-\d{6}$/ })).toBeVisible();
  expect(await stock(m)).toEqual({ OLD1: 6, NEW1: 25 });
  expect((await movements(m)).map((x) => [x.type, x.quantityDelta])).toEqual([['WriteOffDamaged', -5]]);
});
