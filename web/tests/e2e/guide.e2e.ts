import path from 'node:path';
import { stockUp } from './otherPages.ts';
import { api, branchId, createMedicine, expect, gtin, ownerToken, scan, test, type Journey } from './pharmacy.ts';
import type { Page } from '@playwright/test';

// Not a test of the application: makes the pictures of docs/user-guide from invented data.
//   PHARMACY_E2E_GUIDE=1 npm run e2e -- guide --project ar
const FOLDER = path.resolve(import.meta.dirname, '../../../docs/user-guide/pictures');
const key = () => ({ 'Idempotency-Key': crypto.randomUUID() });

test.skip(!process.env.PHARMACY_E2E_GUIDE, 'only when the pictures are wanted');
test.describe.configure({ mode: 'serial' });

const shot = async (page: Page, name: string, height = 720) => {
  await page.setViewportSize({ width: 1180, height });
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await expect(page.getByRole('main').getByText('جارٍ التحميل', { exact: false })).toHaveCount(0);
  await page.mouse.move(590, 5); // else the menu item under the pointer looks chosen
  await page.waitForTimeout(400); // the last pictures and texts
  await page.screenshot({ path: path.join(FOLDER, `${name}.png`) });
};

const today = (page: Page) => page.getByLabel('الفترة').selectOption({ label: 'اليوم' });

interface Shop {
  painkiller: { id: string; barcode: string };
  vitamin: { id: string; barcode: string };
  antibiotic: { id: string; barcode: string };
  supplier: string;
}
let shop: Shop;

async function prepare(journey: Journey): Promise<Shop> {
  const token = await ownerToken();
  const settings = await fetchEtag(token, '/settings/organization');
  await api(token, 'PATCH', '/settings/organization', { values: { MedicineNameDisplay: 'UiLanguagePrimary' } }, { 'If-Match': settings });
  const { id: categoryId } = await api<{ id: string }>(token, 'POST', '/catalog/categories', { nameEn: 'General', nameAr: 'أدوية عامة' });
  const make = async (nameAr: string, nameEn: string, packPrice: number, prescriptionClass = 'OTC') => {
    const m = await createMedicine({ tradeNameAr: nameAr, tradeNameEn: nameEn, categoryId, prescriptionClass, packSize: 20, baseUnitNameAr: 'قرص', price: { packPrice }, barcodes: [{ code: gtin(), format: 'Gtin' }] });
    const saved = await api<{ barcodes: { code: string }[] }>(token, 'GET', `/catalog/medicines/${m.id}`);
    await stockUp(m.id, 400, 1.1);
    return { id: m.id, barcode: saved.barcodes[0].code };
  };
  const supplier = 'شركة النيل التجريبية للتوريد';
  await api(token, 'POST', '/suppliers', { nameAr: supplier, nameEn: 'Nile Demo Supplies', phone: '0223456789', paymentTermsDays: 30 });
  await api(token, 'POST', '/suppliers', { nameAr: 'مخزن الدلتا التجريبي', nameEn: 'Delta Demo Store' });
  void journey;
  return {
    painkiller: await make('مسكّن تجريبي 500 مجم', 'Demo Painkiller 500 mg', 30),
    vitamin: await make('فيتامين تجريبي', 'Demo Vitamin', 85),
    antibiotic: await make('مضاد حيوي تجريبي', 'Demo Antibiotic', 120, 'PrescriptionOnly'),
    supplier,
  };
}

async function fetchEtag(token: string, url: string): Promise<string> {
  const response = await fetch(`${(await import('./environment.ts')).API_URL}/api/v1${url}`, { headers: { Authorization: `Bearer ${token}` } });
  return response.headers.get('etag')!;
}

test('cashier', async ({ journey, page }) => {
  shop = await prepare(journey);
  const cashier = await journey.user('CASHIER', 'سارة محمود');
  await page.setViewportSize({ width: 1180, height: 720 });
  await page.goto('/login');
  await expect(journey.button('auth:login.submit')).toBeVisible();
  await page.setViewportSize({ width: 1180, height: 520 });
  await page.screenshot({ path: path.join(FOLDER, 'sign-in.png') });
  await journey.signIn(cashier.email);

  await journey.menu('cashSessions').click();
  await journey.field('cash:openingFloatInput').fill('200');
  await shot(page, 'cash-open', 520);
  await journey.button('cash:open').click();
  await expect(journey.button('cash:open')).toHaveCount(0);

  await journey.menu('pos').click();
  const search = page.getByRole('combobox', { name: journey.t('pos:search') }).or(journey.field('pos:search')).first();
  for (const m of [shop.painkiller, shop.vitamin]) {
    await search.click();
    await scan(page, m.barcode);
    await page.waitForTimeout(700);
  }
  await shot(page, 'pos-cart');
  await journey.button('pos:pay').click();
  const dialog = page.getByRole('dialog');
  await journey.field('pos:payment.cash', dialog).fill('200');
  await shot(page, 'pos-payment');
  await journey.button('pos:payment.complete', dialog).click();
  await expect(page.getByText(journey.t('pos:completed.title'))).toBeVisible();

  await journey.menu('sales').click();
  await page.getByRole('table').getByRole('link').first().click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('CAI01');
  await shot(page, 'sale', 760);
  await journey.menu('cashSessions').click();
  await page.getByRole('link', { name: journey.t('cash:close'), exact: true }).or(journey.button('cash:close')).first().click();
  await expect(page.getByText(journey.t('cash:denominations')).first()).toBeVisible();
  await shot(page, 'cash-close', 820);
});

test('storekeeper', async ({ journey, page }) => {
  const keeper = await journey.user('INVENTORY', 'محمد إبراهيم');
  await journey.signIn(keeper.email);
  await page.goto(`/b/${await branchId()}/procurement/receipts/new`);
  await journey.field('receipts:supplier').fill('شركة النيل');
  await page.getByRole('option', { name: shop.supplier }).click();
  await journey.field('receipts:deliveryNote').fill('DN-1042');
  await journey.field('receipts:scan').click();
  await scan(page, shop.painkiller.barcode);
  await expect(journey.field('receipts:line.batch')).toBeFocused();
  for (const text of ['B2041', `11/${new Date().getFullYear() + 2}`, '50', '5', '21.50']) {
    await page.keyboard.press('ControlOrMeta+a');
    await page.keyboard.type(text);
    await page.keyboard.press('Enter');
  }
  await shot(page, 'receipt-new', 760);
  await journey.button('receipts:post.open').click();
  await shot(page, 'receipt-post', 640);
  await journey.button('receipts:post.confirm', page.getByRole('dialog')).click();
  await expect(journey.text('receipts:messages.posted')).toBeVisible();
  await journey.menu('goodsReceipts').click();
  await shot(page, 'receipts', 560);
  await journey.menu('expiringStock').click();
  await shot(page, 'expiring-stock', 620);

  await journey.menu('stockLevels').click();
  await shot(page, 'stock-levels', 560);
  await page.getByRole('main').getByRole('link', { name: 'مسكّن تجريبي' }).click();
  await expect(page.getByRole('table', { name: journey.t('stock:card.title') }).locator('tbody tr').first()).toBeVisible();
  await shot(page, 'stock-card', 720);
  await journey.menu('stockAdjustments').click();
  await journey.link('stockDocuments:adjustments.new').click();
  await journey.field('stockDocuments:scan').click();
  await scan(page, shop.painkiller.barcode);
  await page.getByRole('listitem').filter({ hasText: 'B2041' }).getByRole('button').click();
  const line = page.getByRole('group', { name: /مسكّن/ });
  await journey.field('stockDocuments:line.action', line).selectOption('Decrease');
  await journey.field('stockDocuments:line.units', line).fill('20');
  await journey.field('common:reason', line).selectOption('CountCorrection');
  await shot(page, 'adjustment-new', 720);
});

test('pharmacist', async ({ journey, page }) => {
  const pharmacist = await journey.user('PHARMACIST', 'د. منى عادل');
  await journey.signIn(pharmacist.email);
  await journey.menu('medicines').click();
  await shot(page, 'medicines', 620);
  await page.goto(`/catalog/medicines/${shop.antibiotic.id}`);
  await shot(page, 'medicine', 760);
  const branch = await branchId();
  const patient = await api<{ id: string }>(pharmacist.token, 'POST', '/patients', { fullName: 'هدى سمير', mobilePhone: '01012345678' });
  await api(pharmacist.token, 'POST', `/patients/${patient.id}/consents`, { purpose: 'MedicalDataStorage', status: 'Granted', method: 'Verbal' });
  await api(pharmacist.token, 'POST', `/patients/${patient.id}/allergies`, { substanceText: 'اللاتكس', severity: 'Moderate', reaction: 'طفح جلدي', source: 'PatientReported' }).catch(() =>
    api(pharmacist.token, 'POST', `/patients/${patient.id}/allergies`, { substanceText: 'اللاتكس', severity: 'Unknown', source: 'PatientReported' }));
  await page.goto(`/patients/${patient.id}`);
  await shot(page, 'patient', 820);
  const url = `/branches/${branch}/prescriptions`;
  const rx = await api<{ id: string }>(pharmacist.token, 'POST', url, {
    patientId: patient.id, prescriber: { fullName: 'د. أحمد سمير' }, prescriptionDate: new Date().toLocaleDateString('en-CA', { timeZone: 'Africa/Cairo' }),
    items: [{ medicineId: shop.antibiotic.id, prescribedQuantity: 1, prescribedUnit: 'Pack', dosage: 'قرص واحد', frequency: 'كل 12 ساعة', durationDays: 7 }],
  }, key());
  await page.goto(`/b/${branch}/prescriptions/${rx.id}`);
  await shot(page, 'prescription', 860);
  await journey.button('prescriptions:submit').first().click();
  await page.getByRole('dialog').getByRole('button').last().click();
  await expect(journey.text('prescriptions:messages.submitted')).toBeVisible();
  await page.goto(`/b/${branch}/prescriptions/${rx.id}/verify`);
  await shot(page, 'prescription-verify', 860);
});

test('manager', async ({ journey, page }) => {
  const manager = await journey.user('MANAGER', 'كريم حسن');
  await journey.signIn(manager.email);
  await journey.menu('users').click();
  await shot(page, 'users', 560);
  await journey.link('users:new.title').click();
  await journey.field('users:fullName').fill('ياسمين علي');
  await journey.field('users:email').fill('yasmin@example.eg');
  await shot(page, 'user-new', 700);
  await journey.menu('branchSettings').click();
  await journey.button('common:unsaved.leave', page.getByRole('dialog')).click();
  await shot(page, 'branch-settings', 700);
  await journey.menu('dailySales').click();
  await today(page);
  await shot(page, 'daily-sales', 620);

  // Found stock without a cost waits for the manager.
  const keeper = await journey.user('INVENTORY', 'محمد إبراهيم');
  const url = `/branches/${await branchId()}/inventory/adjustments`;
  const found = { quantity: 40, reasonCode: 'FoundStock', newBatch: { medicineId: shop.vitamin.id, batchNumber: 'V3107', expiry: `08/${new Date().getFullYear() + 2}`, unitCost: 0 } };
  const { id } = await api<{ id: string }>(keeper.token, 'POST', url, { lines: [found] });
  await api(keeper.token, 'POST', `${url}/${id}/submit`, undefined, key());
  await page.goto(`/b/${await branchId()}/inventory/adjustments/${id}`);
  await expect(journey.button('stockDocuments:approve.open')).toBeVisible();
  await shot(page, 'adjustment-approve', 640);
});

test('accountant and owner', async ({ journey, page }) => {
  const accountant = await journey.user('ACCOUNTANT', 'ليلى مصطفى');
  await journey.signIn(accountant.email);
  await journey.menu('grossProfit').click();
  await today(page);
  await shot(page, 'profit', 620);
  await journey.menu('cashDifferences').click();
  await shot(page, 'cash-differences', 560);
  await journey.menu('stockValue').click();
  await shot(page, 'stock-value', 620);
  await journey.button('navigation:signOut').click();

  const owner = await journey.user('OWNER', 'عمر المالك');
  await journey.submitSignIn(owner.email, 'Nile-Pharma-2026');
  await journey.menu('organizationSettings').click();
  await shot(page, 'organization-settings', 700);
  await journey.menu('roles').click();
  await shot(page, 'roles', 700);
  await journey.menu('audit').click();
  await shot(page, 'audit', 700);

  await page.goto('/catalog/medicines/import');
  await journey.field('medicineImport:options.createMissingReferenceData').check();
  const columns = 'barcodes,tradeNameEn,tradeNameAr,category,dosageForm,packSize,baseUnitNameEn,sellingPrice,prescriptionClass';
  const rows = [
    `${gtin()},Demo Syrup,شراب تجريبي,أدوية عامة,Syrup,1,bottle,55.5,OTC`,
    `${shop.vitamin.barcode},,,,,,,90,`,
    '6.22116E+12,Demo Capsules,كبسولات تجريبية,أدوية عامة,Capsule,20,capsule,48,OTC',
  ];
  const chooser = page.waitForEvent('filechooser');
  await page.locator('label', { has: page.locator('input[type=file]:enabled') }).click();
  await (await chooser).setFiles({ name: 'medicines.csv', mimeType: 'text/csv', buffer: Buffer.from(['\uFEFF' + columns, ...rows].join('\r\n')) });
  await expect(page.getByRole('table', { name: journey.t('medicineImport:rows.title') })).toBeVisible();
  await page.setViewportSize({ width: 1180, height: 760 });
  await page.getByRole('heading', { name: journey.t('medicineImport:preview.title') }).evaluate((e) => e.scrollIntoView());
  await shot(page, 'medicine-import', 760);
});
