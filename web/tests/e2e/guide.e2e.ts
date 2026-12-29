import path from 'node:path';
import type { Locator, Page } from '@playwright/test';
import { drawerOf, ok, send } from './counter.ts';
import { backups, busyDay, change, day, person, shop } from './guideShop.ts';
import { branchId, expect, gtin, scan, test, type Journey, type User } from './pharmacy.ts';

// Not a test of the application: makes the pictures of docs/user-guide from invented data (guideShop.ts).
//   PHARMACY_E2E_GUIDE=1 npm run e2e -- guide --project ar
// One chapter for each part of the guide, in the order of a day; a chapter finds what the ones before it did. For a new part of the
// application add a chapter before "purchasing" (`enter`, open the page, `shot`), and link its pictures in the guide. While writing it,
// run it alone with `-g "name of the chapter"`: people and medicines are made when they are first asked for.
const FOLDER = path.resolve(import.meta.dirname, '../../../docs/user-guide/pictures');
const WIDTH = 1180;

test.skip(!process.env.PHARMACY_E2E_GUIDE, 'only when the pictures are wanted');
test.describe.configure({ mode: 'serial', timeout: 240_000 });

/**
 * A picture of the page. Without a height it is as high as the page, within limits. A table that does not fit makes it wider; a very wide
 * one is shown without the menu, so that it stays readable. `least`: the width
 * for a table whose names are squeezed although it fits. `from`: only the page from this heading on, also without the menu.
 * `warns`: the red message is what the picture shows.
 */
async function shot(page: Page, name: string, { height, least = WIDTH, from, warns = false }: { height?: number; least?: number; from?: Locator; warns?: boolean } = {}): Promise<void> {
  const main = page.getByRole('main');
  await page.setViewportSize({ width: least, height: height ?? 720 });
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await page.waitForTimeout(500); // the text about loading comes a moment later than the page
  await expect(main.getByText('جارٍ التحميل', { exact: false })).toHaveCount(0);
  await expect(main.getByRole('alert'), 'an error on the page').toHaveCount(warns ? 1 : 0);
  const hidden = await main.evaluate((m) => Math.max(0, ...[...m.querySelectorAll('.overflow-x-auto')].map((box) => box.scrollWidth - box.clientWidth)));
  const width = hidden > 0 ? least + hidden + 160 : least; // 160 for the names, which are squeezed first
  await page.setViewportSize({ width, height: height ?? 720 });
  const end = await main.evaluate((m) => Math.max(...[...m.children].map((c) => c.getBoundingClientRect().bottom + window.scrollY)));
  await page.setViewportSize({ width, height: height ?? Math.round(Math.min(1120, Math.max(520, end + 24))) });
  await page.evaluate(() => window.scrollTo(0, 0)); // a click further down moved it
  await page.mouse.move(590, 5); // else the menu item under the pointer looks chosen
  await page.waitForTimeout(400); // the last pictures and texts
  const file = path.join(FOLDER, `${name}.png`);
  const box = (await main.boundingBox())!;
  if (from) {
    const top = (await from.evaluate((e) => e.getBoundingClientRect().top + window.scrollY)) - 20;
    await page.screenshot({ path: file, fullPage: true, clip: { x: box.x, y: top, width: box.width, height: Math.min(height ?? 1120, end + 24 - top) } });
  } else if (width > 1500) {
    await page.screenshot({ path: file, clip: { x: box.x, y: box.y, width: box.width, height: page.viewportSize()!.height - box.y } });
  } else {
    await page.screenshot({ path: file });
  }
}

/** The person signs in, after whoever was there signed out. */
async function enter(journey: Journey, user: User): Promise<void> {
  const out = journey.button('navigation:signOut');
  if (await out.isVisible()) {
    await out.click();
    await expect(journey.button('auth:login.submit')).toBeVisible();
  }
  await journey.signIn(user.email);
}

/** A photo of the paper that the invented patient brings. */
async function prescriptionPaper(page: Page): Promise<Uint8Array<ArrayBuffer>> {
  const desk = await page.context().newPage();
  await desk.setViewportSize({ width: 420, height: 440 });
  await desk.setContent(`<body dir="rtl" style="margin:0;padding:28px;font:18px Tahoma;background:#fdfcf6;color:#233"><h2 style="margin:0">د. أحمد سمير</h2><p style="margin:4px 0 0">عيادة تجريبية</p><hr>
    <p>المريض: هدى سمير</p><p>التاريخ: ${day().split('-').reverse().join('/')}</p><p dir="ltr" style="font:italic 26px Georgia">R/</p><p>مضاد حيوي تجريبي – علبة واحدة</p><p>كبسولة كل 12 ساعة لمدة 7 أيام</p></body>`);
  const picture = new Uint8Array(await desk.screenshot());
  await desk.close();
  return picture;
}

const section = (journey: Journey, key: string) => journey.page.getByRole('heading', { name: journey.t(key), exact: true });
const period = (journey: Journey, preset: string) => journey.field('reports:periodLabel').selectOption(preset);

test('cashier', async ({ journey, page }) => {
  const s = await shop();
  const cashier = await person(journey, 'cashier');
  await page.setViewportSize({ width: WIDTH, height: 520 });
  await page.goto('/login');
  await expect(journey.button('auth:login.submit')).toBeVisible();
  await page.screenshot({ path: path.join(FOLDER, 'sign-in.png') });
  await journey.signIn(cashier.email);

  await journey.menu('cashSessions').click();
  await journey.field('cash:openingFloatInput').fill('200');
  await shot(page, 'cash-open');
  await journey.button('cash:open').click();
  await expect(journey.button('cash:open')).toHaveCount(0);

  await journey.menu('pos').click();
  const search = page.getByRole('combobox', { name: journey.t('pos:search') }).or(journey.field('pos:search')).first();
  for (const m of [s.painkiller, s.vitamin]) {
    await search.click();
    await scan(page, m.barcode);
    await page.waitForTimeout(700);
  }
  await shot(page, 'pos-cart', { height: 720 });
  await journey.button('pos:pay').click();
  const dialog = page.getByRole('dialog');
  await journey.field('pos:payment.cash', dialog).fill('200');
  await shot(page, 'pos-payment', { height: 720 });
  await journey.button('pos:payment.complete', dialog).click();
  await expect(page.getByText(journey.t('pos:completed.title'))).toBeVisible();

  // The next customer wants a medicine that is out of stock.
  await search.fill('خافض حرارة');
  await expect(page.getByRole('listbox').getByRole('option')).toHaveCount(1);
  await page.keyboard.press('Enter');
  await expect(journey.text('pos:alternatives.title')).toBeVisible();
  await shot(page, 'pos-alternatives', { height: 720, warns: true });

  await journey.menu('sales').click();
  await page.getByRole('table').getByRole('link').first().click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('CAI01');
  await shot(page, 'sale');
  await journey.menu('cashSessions').click();
  await page.getByRole('link', { name: journey.t('cash:close'), exact: true }).or(journey.button('cash:close')).first().click();
  await expect(page.getByText(journey.t('cash:denominations')).first()).toBeVisible();
  await shot(page, 'cash-close');

  // Twenty pounds are missing: the first count is refused, the second explains it.
  const close = `/cash-sessions/${await drawerOf(cashier)}/close`;
  expect((await send(cashier.token, 'POST', close, { countedCash: 295 })).code).toBe('SALES.VARIANCE_REASON_REQUIRED');
  await ok(cashier.token, 'POST', close, { countedCash: 295, varianceNote: 'خطأ في الباقي لأحد العملاء' });
});

test('storekeeper', async ({ journey, page }) => {
  const s = await shop();
  await busyDay(journey);
  const keeper = await person(journey, 'storekeeper');
  await enter(journey, keeper);
  await page.goto(`/b/${await branchId()}/procurement/receipts/new`);
  await journey.field('receipts:supplier').fill('شركة النيل');
  await page.getByRole('option', { name: s.supplier }).click();
  await journey.field('receipts:deliveryNote').fill('DN-1042');
  await journey.field('receipts:scan').click();
  await scan(page, s.painkiller.barcode);
  await expect(journey.field('receipts:line.batch')).toBeFocused();
  for (const text of ['B2041', `11/${new Date().getFullYear() + 2}`, '50', '5', '21.50']) {
    await page.keyboard.press('ControlOrMeta+a');
    await page.keyboard.type(text);
    await page.keyboard.press('Enter');
  }
  await shot(page, 'receipt-new');
  await journey.button('receipts:post.open').click();
  await shot(page, 'receipt-post', { height: 640 });
  await journey.button('receipts:post.confirm', page.getByRole('dialog')).click();
  await expect(journey.text('receipts:messages.posted')).toBeVisible();
  await journey.menu('goodsReceipts').click();
  await shot(page, 'receipts');
  await journey.menu('expiringStock').click();
  await shot(page, 'expiring-stock');

  await journey.menu('stockLevels').click();
  await shot(page, 'stock-levels');
  await page.getByRole('main').getByRole('link', { name: s.painkiller.arabicName }).click();
  await expect(page.getByRole('table', { name: journey.t('stock:card.title') }).locator('tbody tr').first()).toBeVisible();
  await shot(page, 'stock-card');
  await journey.menu('stockAdjustments').click();
  await journey.link('stockDocuments:adjustments.new').click();
  await journey.field('stockDocuments:scan').click();
  await scan(page, s.painkiller.barcode);
  await page.getByRole('listitem').filter({ hasText: 'B2041' }).getByRole('button').click();
  const line = page.getByRole('group', { name: /مسكّن/ });
  await journey.field('stockDocuments:line.action', line).selectOption('Decrease');
  await journey.field('stockDocuments:line.units', line).fill('20');
  await journey.field('common:reason', line).selectOption('CountCorrection');
  await shot(page, 'adjustment-new');
});

test('stocktake', async ({ journey, page }) => {
  const s = await shop();
  await busyDay(journey);
  const [keeper, manager] = [await person(journey, 'storekeeper'), await person(journey, 'manager')];
  const { id } = await ok<{ id: string }>(keeper.token, 'POST', '/inventory/stocktakes', { type: 'Cycle', note: 'الرف الثالث', medicineIds: [s.vitamin.id, s.syrup.id, s.drops.id] });
  const path = `/inventory/stocktakes/${id}`;
  await change(keeper.token, 'POST', `${path}/start`, undefined, path);
  const { items } = await ok<{ items: { id: string; batchNumber: string }[] }>(keeper.token, 'GET', `${path}/lines`);
  const batches = (await ok<{ items: { batchNumber: string; onHand: number }[] }>(manager.token, 'GET', '/inventory/batches?limit=100')).items;
  const count = (line: (typeof items)[number]) => {
    const difference = { V2045: -20, S0940: 1 }[line.batchNumber] ?? 0;
    return ok(keeper.token, 'PUT', `${path}/lines/${line.id}`, { countedQuantity: batches.find((b) => b.batchNumber === line.batchNumber)!.onHand + difference });
  };
  for (const line of items.slice(0, 3)) await count(line);
  await enter(journey, keeper);
  await page.goto(`/b/${await branchId()}${path}`);
  await expect(page.getByRole('table', { name: journey.t('stocktakes:lines') }).locator('tbody tr')).toHaveCount(items.length);
  await shot(page, 'stocktake-count');
  for (const line of items.slice(3)) await count(line);
  await change(keeper.token, 'POST', `${path}/submit`, undefined, path);
  await enter(journey, manager);
  await page.goto(`/b/${await branchId()}${path}`);
  await expect(journey.button('stocktakes:approve.open')).toBeVisible();
  await shot(page, 'stocktake-approve');
});

test('pharmacist', async ({ journey, page }) => {
  const s = await shop();
  const { token, ...pharmacist } = await person(journey, 'pharmacist');
  await enter(journey, { token, ...pharmacist });
  await journey.menu('medicines').click();
  await shot(page, 'medicines');
  await page.goto(`/catalog/medicines/${s.antibiotic.id}`);
  await shot(page, 'medicine', { height: 760 });
  await page.goto(`/catalog/medicines/${s.feverReducer.id}`);
  await journey.button('catalog:alternatives.suggest').click();
  await expect(page.getByRole('table', { name: journey.t('catalog:alternatives.suggestions') })).toBeVisible();
  await shot(page, 'alternatives', { height: 485, from: section(journey, 'catalog:alternatives.title') });

  const branch = await branchId();
  const patient = await ok<{ id: string }>(token, 'POST', '!/patients', { fullName: 'هدى سمير', mobilePhone: '01012345678', birthYear: 1964, confirmNotDuplicate: true });
  const file = `!/patients/${patient.id}`;
  await ok(token, 'POST', `${file}/consents`, { purpose: 'MedicalDataStorage', status: 'Granted', method: 'Verbal' });
  await ok(token, 'POST', `${file}/allergies`, { substanceText: 'اللاتكس', severity: 'Moderate', reaction: 'طفح جلدي', source: 'PatientReported' });
  for (const [name, onsetYear] of [['ارتفاع ضغط الدم', 2016], ['السكر من النوع الثاني', 2019]]) await ok(token, 'POST', `${file}/conditions`, { name, code: null, codeSystem: null, onsetYear });
  await ok(token, 'POST', `${file}/notes`, { text: 'تفضل الشراب على الأقراص الكبيرة.', amendsNoteId: null });
  await ok(token, 'POST', '/cash-sessions', { openingFloat: 0 });
  const cashSessionId = await drawerOf({ token, ...pharmacist });
  for (const [m, quantity, price] of [[s.vitamin, 1, 85], [s.painkiller, 2, 30]] as const)
    await ok(token, 'POST', '/sales', { cashSessionId, patientId: patient.id, lines: [{ medicineId: m.id, unit: 'Pack', quantity }], payments: [{ method: 'Cash', tenderedAmount: price * quantity }], expectedTotal: price * quantity });
  await page.goto(`/patients/${patient.id}`);
  await shot(page, 'patient', { height: 995 });
  await journey.button('patients:conditions.open').click();
  await journey.button('patients:notes.open').click();
  await expect(page.getByText('تفضل الشراب')).toBeVisible();
  await shot(page, 'patient-medical', { height: 480, from: section(journey, 'patients:conditions.title') });
  await journey.button('patients:history.openMedications').click();
  await expect(page.getByRole('table', { name: journey.t('patients:history.medications') })).toBeVisible();
  await shot(page, 'patient-history', { height: 560, from: section(journey, 'patients:history.medications') });

  const rx = await ok<{ id: string }>(token, 'POST', '/prescriptions', {
    patientId: patient.id, prescriber: { fullName: 'د. أحمد سمير' }, prescriptionDate: day(),
    items: [{ medicineId: s.antibiotic.id, prescribedQuantity: 1, prescribedUnit: 'Pack', dosage: 'كبسولة واحدة', frequency: 'كل 12 ساعة', durationDays: 7 }],
  });
  const paper = new FormData();
  paper.append('file', new Blob([await prescriptionPaper(page)], { type: 'image/png' }), 'prescription.png');
  await ok(token, 'POST', `/prescriptions/${rx.id}/attachments`, paper);
  await page.goto(`/b/${branch}/prescriptions/${rx.id}`);
  await expect(page.getByText(journey.t('prescriptions:attachments.empty'))).toHaveCount(0);
  await shot(page, 'prescription');
  await journey.button('prescriptions:submit').first().click();
  await page.getByRole('dialog').getByRole('button').last().click();
  await expect(journey.text('prescriptions:messages.submitted')).toBeVisible();
  await page.goto(`/b/${branch}/prescriptions/${rx.id}/verify`);
  await shot(page, 'prescription-verify');

  // A letter about one batch.
  const { items } = await ok<{ items: { id: string; batchNumber: string }[] }>(token, 'GET', `/inventory/batches?medicineId=${s.drops.id}`);
  await page.goto(`/b/${branch}/stock/batches/${items.find((b) => b.batchNumber === 'D7720')!.id}`);
  const dialog = page.getByRole('dialog');
  await journey.button('stock:quarantine.open').click();
  await journey.field('common:reason', dialog).fill('خطاب من المورد: لون القطرة غير طبيعي');
  await journey.field('stock:quarantine.reference', dialog).fill('SQ-118');
  await journey.button('stock:quarantine.confirm', dialog).click();
  await expect(journey.button('stock:quarantine.release')).toBeVisible();
  await shot(page, 'batch-quarantine', { height: 700 });

  await page.goto('/settings/account');
  await journey.link('auth:mfa.turnOn').click();
  await journey.field('auth:currentPassword').fill('Nile-Pharma-2026');
  await journey.button('auth:mfa.next').click();
  await expect(page.getByRole('img', { name: journey.t('auth:mfa.qr') })).toBeVisible();
  await shot(page, 'two-step');
});

test('manager', async ({ journey, page }) => {
  const s = await shop();
  await busyDay(journey);
  const manager = await person(journey, 'manager');
  await enter(journey, manager);
  await expect(page.getByRole('img', { name: journey.t('dashboard:trend.summary').split('.')[0] })).toBeVisible();
  await shot(page, 'dashboard');
  await journey.menu('users').click();
  await shot(page, 'users');
  await journey.link('users:new.title').click();
  await journey.field('users:fullName').fill('ياسمين علي');
  await journey.field('users:email').fill('yasmin@example.eg');
  await page.getByRole('checkbox', { name: 'الكاشير', exact: true }).check();
  await shot(page, 'user-new');
  await journey.menu('branchSettings').click();
  await journey.button('common:unsaved.leave', page.getByRole('dialog')).click();
  await shot(page, 'branch-settings', { height: 700 });
  await journey.menu('dailySales').click();
  await period(journey, 'Today');
  await shot(page, 'daily-sales');
  await journey.menu('salesAnalysis').click();
  await period(journey, 'Today');
  await shot(page, 'sales-analysis');

  // Found stock without a cost waits for the manager.
  const keeper = await person(journey, 'storekeeper');
  const found = { quantity: 40, reasonCode: 'FoundStock', newBatch: { medicineId: s.vitamin.id, batchNumber: 'V3107', expiry: `08/${new Date().getFullYear() + 2}`, unitCost: 0 } };
  const { id } = await ok<{ id: string }>(keeper.token, 'POST', '/inventory/adjustments', { lines: [found] });
  await ok(keeper.token, 'POST', `/inventory/adjustments/${id}/submit`);
  await page.goto(`/b/${await branchId()}/inventory/adjustments/${id}`);
  await expect(journey.button('stockDocuments:approve.open')).toBeVisible();
  await shot(page, 'adjustment-approve');
});

test('expenses', async ({ journey, page }) => {
  await busyDay(journey);
  const accountant = await person(journey, 'accountant');
  const { token } = accountant;
  const categories: Record<string, string> = {};
  for (const [nameAr, nameEn] of [['إيجار', 'Rent'], ['كهرباء ومياه', 'Electricity and water'], ['نظافة', 'Cleaning'], ['إنترنت وتليفون', 'Internet and telephone']])
    categories[nameEn] = (await ok<{ id: string }>(token, 'POST', '!/expense-categories', { nameAr, nameEn })).id;
  for (const [category, amount, paymentMethod, description] of [['Cleaning', 90, 'Cash', 'أدوات نظافة'], ['Internet and telephone', 115, 'MobileWallet', 'اشتراك الإنترنت']] as const)
    await ok(token, 'POST', '/expenses', { expenseCategoryId: categories[category], amount, expenseDate: day(), paymentMethod, paymentSource: 'External', description });
  await enter(journey, accountant);
  await journey.menu('expenses').click();
  await journey.link('expenses:new').click();
  await expect(page.getByRole('heading', { level: 1, name: journey.t('expenses:new') })).toBeVisible();
  await journey.field('expenses:category').selectOption('كهرباء ومياه');
  await page.getByLabel(journey.t('expenses:amountInput', { currency: 'EGP' })).fill('140');
  await journey.field('expenses:method').selectOption('Cash');
  await journey.field('expenses:reference').fill('88213');
  await journey.field('expenses:description').fill('فاتورة كهرباء الشهر');
  await shot(page, 'expense-new');
  await journey.button('expenses:record').click();
  await expect(journey.text('expenses:messages.recorded')).toBeVisible();
  await journey.menu('expensesReport').click();
  await period(journey, 'Last7Days');
  await shot(page, 'expenses-report');
});

test('accountant', async ({ journey, page }) => {
  await busyDay(journey);
  const accountant = await person(journey, 'accountant');
  // Two files of long periods are made in the background meanwhile.
  for (const reportType of ['sales/daily', 'profit'])
    await ok(accountant.token, 'POST', '!/report-exports', { reportType, branchId: await branchId(), parameters: { from: day(-800), to: day(), lang: 'ar' }, format: 'csv' });
  await enter(journey, accountant);
  await journey.menu('grossProfit').click();
  await period(journey, 'Today');
  await shot(page, 'profit');
  await journey.menu('cashDifferences').click();
  await shot(page, 'cash-differences');
  await journey.menu('stockValue').click();
  await shot(page, 'stock-value', { least: 1400 });
  await journey.menu('operatingSummary').click();
  await period(journey, 'Last7Days');
  await shot(page, 'operating-summary');
  await journey.menu('myFiles').click();
  await expect(page.getByRole('row').filter({ hasText: journey.t('exports:statuses.Completed') })).toHaveCount(2, { timeout: 120_000 });
  await shot(page, 'my-files');
});

test('owner', async ({ journey, page }) => {
  const s = await shop();
  const owner = await person(journey, 'owner');
  await enter(journey, owner);
  await journey.menu('organizationSettings').click();
  await shot(page, 'organization-settings', { height: 700 });
  await journey.menu('roles').click();
  await shot(page, 'roles', { height: 700 });
  const roles = await ok<{ id: string; systemCode: string }[]>(owner.token, 'GET', '!/roles');
  const copy = await ok<{ id: string }>(owner.token, 'POST', `!/roles/${roles.find((r) => r.systemCode === 'CASHIER')!.id}/clone`, { nameAr: 'كاشير أول', nameEn: 'Senior cashier' });
  await page.goto(`/settings/roles/${copy.id}/edit`);
  await journey.field('users:rolesPage.discount').fill('7.5');
  await shot(page, 'role-edit', { height: 860 });

  await page.goto('/audit');
  await shot(page, 'audit', { height: 760 });
  const { token } = await person(journey, 'cashier');
  expect((await send(token, 'POST', '!/roles', {})).status).toBe(403);
  await journey.link('audit:activity.title').click();
  await expect(async () => {
    await page.reload(); // the list is written a moment later
    await expect(page.getByRole('row').filter({ hasText: '403' })).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 30_000 });
  await shot(page, 'audit-activity', { height: 760 });
  await page.goto('/audit/chain');
  await journey.button('audit:chain.start').click();
  await expect(page.getByRole('row').filter({ hasText: owner.fullName })).toContainText(journey.t('audit:chain.results.Passed'), { timeout: 120_000 });
  await shot(page, 'audit-check');

  const { items } = await ok<{ items: { id: string }[] }>(owner.token, 'GET', '!/patients?phone=01012345678');
  if (items.length > 0) {
    await page.goto(`/patients/${items[0].id}`);
    await journey.button('patients:accessLog.open').click();
    await expect(page.getByRole('table', { name: journey.t('patients:accessLog.title') })).toBeVisible();
    await shot(page, 'patient-requests', { height: 700, from: section(journey, 'patients:requests.title') });
  }

  await page.goto('/catalog/medicines/import');
  await journey.field('medicineImport:options.createMissingReferenceData').check();
  const columns = 'barcodes,tradeNameEn,tradeNameAr,category,dosageForm,packSize,baseUnitNameEn,sellingPrice,prescriptionClass';
  const rows = [
    `${gtin()},Demo Syrup,شراب تجريبي,أدوية عامة,Syrup,1,bottle,55.5,OTC`,
    `${s.vitamin.barcode},,,,,,,90,`,
    '6.22116E+12,Demo Capsules,كبسولات تجريبية,أدوية عامة,Capsule,20,capsule,48,OTC',
  ];
  const chooser = page.waitForEvent('filechooser');
  await page.locator('label', { has: page.locator('input[type=file]:enabled') }).click();
  await (await chooser).setFiles({ name: 'medicines.csv', mimeType: 'text/csv', buffer: Buffer.from(['\uFEFF' + columns, ...rows].join('\r\n')) });
  await expect(page.getByRole('table', { name: journey.t('medicineImport:rows.title') })).toBeVisible();
  await shot(page, 'medicine-import', { height: 600, from: section(journey, 'medicineImport:preview.title') });
});

// Last, so that its documents are not in the other pictures.
test('notifications', async ({ journey, page }) => {
  const manager = await person(journey, 'manager');
  await enter(journey, manager);
  await journey.menu('notificationRules').click();
  await shot(page, 'notification-rules', { height: 800 });

  await backups();
  const owner = await person(journey, 'owner');
  const at = (hours: number) => new Date(Date.now() - hours * 3_600_000).toISOString();
  await ok(owner.token, 'POST', '!/platform/restore-drills', { performedAt: at(70), backupUsedAt: at(72), targetEnvironment: 'كمبيوتر المكتب', measuredRtoMinutes: 45, result: 'Passed', notes: null });
  await enter(journey, owner);
  await journey.menu('operations').click();
  await shot(page, 'operations');
});

test('purchasing', async ({ journey, page }) => {
  const s = await shop();
  const [keeper, manager, accountant] = [await person(journey, 'storekeeper'), await person(journey, 'manager'), await person(journey, 'accountant')];
  const branch = await branchId();
  const { items } = await ok<{ items: { id: string }[] }>(keeper.token, 'GET', `!/suppliers?search=${encodeURIComponent('الدلتا')}`);
  const supplierId = items[0].id;
  const order = await ok<{ id: string }>(keeper.token, 'POST', '/purchase-orders', {
    supplierId, lines: [{ medicineId: s.painkiller.id, orderedPacks: 40, expectedBonusPacks: 4, expectedUnitCostPerPack: 21.5 }, { medicineId: s.vitamin.id, orderedPacks: 10, expectedBonusPacks: 0, expectedUnitCostPerPack: 62 }],
  });
  await ok(keeper.token, 'POST', `/purchase-orders/${order.id}/submit`);
  await enter(journey, manager);
  await page.goto(`/b/${branch}/procurement/purchase-orders/${order.id}`);
  await shot(page, 'purchase-order');
  await ok(manager.token, 'POST', `/purchase-orders/${order.id}/approve`);

  const year = new Date().getFullYear() + 2;
  const line = { bonusPacks: 0, discountPercent: 0 };
  const receipt = await ok<{ id: string; lines: { id: string }[] }>(keeper.token, 'POST', '/goods-receipts', {
    supplierId, supplierDeliveryDate: day(), purchaseOrderId: order.id,
    lines: [{ ...line, medicineId: s.painkiller.id, batchNumber: 'D2210', expiryDate: `09/${year}`, paidPacks: 40, bonusPacks: 4, unitCostPerPack: 21.5 }, { ...line, medicineId: s.vitamin.id, batchNumber: 'D2211', expiryDate: `05/${year}`, paidPacks: 10, unitCostPerPack: 62 }],
  });
  await ok(keeper.token, 'POST', `/goods-receipts/${receipt.id}/post`);
  const back = await ok<{ id: string }>(keeper.token, 'POST', '/supplier-returns', { supplierId, reasonCode: 'Damaged', notes: 'عبوتان مكسورتان', lines: [{ medicineId: s.vitamin.id, quantity: 40 }] });
  await enter(journey, keeper);
  await page.goto(`/b/${branch}/procurement/supplier-returns/${back.id}`);
  await shot(page, 'supplier-return');

  const invoice = await ok<{ id: string }>(accountant.token, 'POST', '/supplier-invoices', {
    supplierId, supplierInvoiceNumber: '4471', invoiceDate: day(), supplierStatedTotal: 1480,
    lines: [{ goodsReceiptLineId: receipt.lines[0].id, invoicedPacks: 40, unitCostPerPack: 21.5 }, { goodsReceiptLineId: receipt.lines[1].id, invoicedPacks: 10, unitCostPerPack: 62 }],
  });
  await ok(accountant.token, 'POST', `/supplier-invoices/${invoice.id}/post`);
  await enter(journey, accountant);
  await page.goto(`/b/${branch}/procurement/supplier-invoices/${invoice.id}`);
  await shot(page, 'supplier-invoice');
  const payment = await ok<{ id: string }>(accountant.token, 'POST', '/supplier-payments', { supplierId, paymentDate: day(), method: 'BankTransfer', bankReference: 'TR-1042', amount: 1000, allocations: [{ supplierInvoiceId: invoice.id, amount: 1000 }] });
  await page.goto(`/b/${branch}/procurement/supplier-payments/${payment.id}`);
  await shot(page, 'supplier-payment');
  await journey.menu('supplierAging').click();
  await shot(page, 'supplier-aging');
});
