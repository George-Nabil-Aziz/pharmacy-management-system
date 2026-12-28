import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Batch, Finding, LowStock, MedicineStock, Movement, ReconciliationRun, ReorderSetting } from './stock';

stubApi();

const I = 'inventory.';
const cashier = { permissions: [`${I}stock.read`, 'catalog.medicines.read'] };
const accountant = { permissions: [`${I}stock.read`, `${I}movements.read`, 'catalog.medicines.read', 'procurement.receipts.read', 'reports.inventory.read', 'reports.export'] };
const keeper = { permissions: [`${I}stock.read`, `${I}batches.read`, `${I}batches.update-metadata`, `${I}movements.read`, `${I}reorder-settings.manage`, 'catalog.medicines.read'] };
const manager = { permissions: [...keeper.permissions, 'catalog.prices.update', 'sales.sales.read', 'reports.inventory.read', `${I}reconciliation.read`] };

const API = '/branches/b1/inventory';
const PAGE = '/b/b1/stock';
const page = <T,>(items: T[], totalCount = items.length) => ({ body: { items, page: 1, pageSize: 25, totalCount } });
const lastQuery = (name: string) => Object.fromEntries(api.sent(name).at(-1)!.url.searchParams);
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
/** The texts of a row, without the invisible marks around numbers. */
const cells = (row: HTMLElement) => [...(row as HTMLTableRowElement).cells].map((c) => c.textContent.replace(/[\u200e\u200f\u061c]/g, '').replace(/\u00a0/g, ' ').trim());

const panadol = { id: 'm1', code: 'MED-000001', tradeNameEn: 'Panadol Extra', tradeNameAr: 'بنادول إكسترا', strengthText: '500 mg', packSize: 20 };
const row: MedicineStock = { medicine: panadol, onHand: 60, reserved: 5, sellable: 45, nearExpiry: 10, expired: 3, quarantined: 7, earliestSellableExpiry: '2027-02-23', reorderMin: 50, isLow: true };
const movement: Movement = {
  id: 'v1', batchId: 'x1', batchNumber: 'AB1', batchSequence: 1, type: 'OpeningBalance', quantityDelta: 100, balanceAfter: 100, sourceDocumentType: 'OpeningBalance', sourceDocumentId: 'd1', sourceDocumentNumber: null,
  occurredAt: '2026-12-01T22:30:00Z', businessDate: '2026-12-02', userId: 'u1',
};
const sale: Movement = { ...movement, id: 'v2', batchSequence: 2, type: 'Sale', quantityDelta: -3, balanceAfter: 97, sourceDocumentType: 'Sale', sourceDocumentId: 's1', sourceDocumentNumber: 'CAI01-INV-2026-000001' };
const batch: Batch = {
  id: 'x1', medicine: panadol, batchNumber: 'AB1', expiryDate: '2027-08-31', supplierId: null, sellingPriceOverride: null, status: 'Active', onHand: 100, reserved: 0, sellable: 100, ineligibleReason: null,
  quarantineReason: null, quarantinedAt: null, quarantinedBy: null, recallReference: null, createdAt: '2026-12-01T22:30:00Z', movements: [movement],
};
const setting: ReorderSetting = { medicine: panadol, minQuantity: 30, maxQuantity: 120, isActive: true, updatedAt: '2026-12-20T08:00:00Z', updatedBy: 'u1', etag: '"7"' };

beforeEach(() => {
  api.on('GET /catalog/medicines/m1', () => ({ body: panadol }));
  api.on('GET /catalog/medicines/search', () => ({ body: { items: [{ ...panadol, dosageForm: { en: 'Tablet', ar: 'قرص' } }] } }));
  api.on('GET /catalog/categories/tree', () => ({ body: [{ id: 'c1', nameEn: 'Painkillers', nameAr: 'مسكنات', children: [] }] }));
});

describe('stock overview', () => {
  // US-04-07-AC1, US-04-07-AC4 (nothing about costs), US-04-07-AC5
  it('shows every quantity of a medicine, and no value when the server sends none', async () => {
    api.on(`GET ${API}/stock`, () => page([row]));
    openAs(PAGE, cashier);
    const table = await screen.findByRole('table', { name: 'Stock levels' });
    expect(cells(within(table).getAllByRole('row')[0]).slice(1)).toEqual(['On hand', 'Reserved', 'Sellable', 'Expires soon', 'Expired', 'Quarantined', 'First to expire', 'Minimum']);
    expect(cells(within(table).getAllByRole('row')[1]).slice(1)).toEqual(['60', '5', '45', '10', '3', '7', '23/02/2027', '50 Low']);
    expect(within(table).getByRole('link', { name: 'Panadol Extra' })).toHaveAttribute('href', '/catalog/medicines/m1'); // no stock card without the permission
    expect(screen.queryByRole('link', { name: 'Stock value report' })).not.toBeInTheDocument();
  });

  // US-04-07-AC4
  it('shows and sorts values for those who may see them, and leads to the reports', async () => {
    api.on(`GET ${API}/stock`, () => page([{ ...row, onHandValue: 1234.5 }]));
    openAs(PAGE, accountant);
    expect(cells((await screen.findAllByRole('row'))[1]).at(-1)).toBe('EGP 1,234.50');
    expect(screen.getByRole('link', { name: 'Panadol Extra' })).toHaveAttribute('href', `${PAGE}/medicines/m1`);
    expect(screen.getByRole('link', { name: 'Stock value report' })).toHaveAttribute('href', '/b/b1/reports/stock');
    expect(screen.getByRole('link', { name: 'Expiring stock report' })).toHaveAttribute('href', '/b/b1/reports/expiry');
    await userEvent.click(button('Value'));
    await waitFor(() => expect(lastQuery(`GET ${API}/stock`)).toEqual({ sort: '-onHandValue' }));
  });

  // US-04-07-AC3
  it('filters and pages on the server', async () => {
    api.on(`GET ${API}/stock`, () => page([row], 60));
    openAs(PAGE, cashier);
    await userEvent.click(await screen.findByRole('button', { name: 'Next' }));
    await waitFor(() => expect(lastQuery(`GET ${API}/stock`)).toEqual({ page: '2' }));
    await userEvent.click(screen.getByLabelText('Low stock'));
    await userEvent.click(screen.getByLabelText('With expired stock'));
    await userEvent.selectOptions(screen.getByLabelText('Category'), await screen.findByRole('option', { name: 'Painkillers' }));
    await userEvent.type(screen.getByLabelText(/^Search by name/), 'pana');
    await waitFor(() => expect(lastQuery(`GET ${API}/stock`)).toEqual({ search: 'pana', categoryId: 'c1', lowStock: 'true', expired: 'true' }));
  });

  // NFR-04-011
  it('is in Arabic, from right to left', async () => {
    api.on(`GET ${API}/stock`, () => page([row]));
    openAs(PAGE, cashier, 'ar');
    const table = await screen.findByRole('table', { name: 'أرصدة المخزون' });
    expect(document.documentElement).toHaveAttribute('dir', 'rtl');
    expect(within(table).getByRole('columnheader', { name: 'المتاح للبيع' })).toBeInTheDocument();
    expect(cells(within(table).getAllByRole('row')[1]).slice(-2)).toEqual(['23/02/2027', '50 منخفض']);
  });
});

describe('stock card', () => {
  const card = `GET ${API}/medicines/m1/stock-card`;

  // US-04-08-AC1, US-04-08-AC4
  it('shows the movements with their balance, document and user, in local time and without costs', async () => {
    api.on(card, () => ({ body: { items: [movement, sale], nextCursor: null } }));
    api.on('GET /users', () => page([{ id: 'u1', fullName: 'منى عادل' }]));
    openAs(`${PAGE}/medicines/m1`, { permissions: [...keeper.permissions, 'sales.sales.read', 'identity.users.read'] });
    expect(await screen.findByRole('heading', { level: 1, name: 'Panadol Extra' })).toBeInTheDocument();
    await screen.findAllByText('منى عادل');
    const rows = within(screen.getByRole('table', { name: 'Stock card' })).getAllByRole('row');
    expect(cells(rows[1])).toEqual(['02/12/2026', '02/12/2026 12:30 AM', 'AB1', 'Opening balance', '+100', '100', 'Opening balance', 'منى عادل']);
    expect(cells(rows[2]).slice(3, 7)).toEqual(['Sale', '-3', '97', 'CAI01-INV-2026-000001']);
    expect(within(rows[2]).getByRole('link', { name: 'CAI01-INV-2026-000001' })).toHaveAttribute('href', '/b/b1/sales/s1');
    expect(within(rows[2]).getByRole('link', { name: 'AB1' })).toHaveAttribute('href', `${PAGE}/batches/x1`);
    expect(screen.queryByRole('button', { name: 'Download CSV file' })).not.toBeInTheDocument();
  });

  // US-04-08-AC4, and the edge case of a document the user may not open
  it('has the cost where the server sends it, and no link to a document the user may not open', async () => {
    api.on(card, () => ({ body: { items: [{ ...sale, unitCost: 2.3456 }], nextCursor: null } }));
    openAs(`${PAGE}/medicines/m1`, accountant);
    const shown = await screen.findByRole('row', { name: /AB1/ });
    expect(cells(shown).at(-1)).toBe('EGP 2.3456');
    expect(within(shown).queryByRole('link')).not.toBeInTheDocument();
  });

  // US-04-08-AC2
  it('is read piece by piece and filtered on the server', async () => {
    api.on(card, ({ url }) => ({ body: url.searchParams.get('cursor') === '8' ? { items: [sale], nextCursor: null } : { items: [movement], nextCursor: '8' } }));
    api.on(`GET ${API}/batches`, () => page([batch]));
    openAs(`${PAGE}/medicines/m1`, keeper);
    await userEvent.click(await screen.findByRole('button', { name: 'Show more' }));
    await waitFor(() => expect(screen.getAllByRole('row')).toHaveLength(3));
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
    await userEvent.selectOptions(await screen.findByLabelText('Batch'), 'AB1');
    await userEvent.selectOptions(screen.getByLabelText('Movement'), 'Sale');
    await userEvent.type(screen.getByLabelText('From'), '2026-10-01');
    await userEvent.type(screen.getByLabelText('To'), '2026-10-31');
    await userEvent.click(screen.getByLabelText('Newest first'));
    await waitFor(() => expect(lastQuery(card)).toEqual({ batchId: 'x1', type: 'Sale', from: '2026-10-01', to: '2026-10-31', newestFirst: 'true' }));
  });

  // US-04-08-AC3
  it('is downloaded with the same filters and the language of the interface', async () => {
    URL.createObjectURL = vi.fn(() => 'blob:file');
    URL.revokeObjectURL = vi.fn();
    let name = '';
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      name = this.download;
    });
    api.on(card, () => ({ body: { items: [sale], nextCursor: null } }));
    api.on(`POST ${API}/medicines/m1/stock-card/export`, () => ({ body: 'file' }));
    openAs(`${PAGE}/medicines/m1?type=Sale`, accountant, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'تنزيل ملف CSV' }));
    await waitFor(() => expect(name).toMatch(/^stock-card-\d{4}-\d\d-\d\d\.csv$/));
    expect(lastQuery(`POST ${API}/medicines/m1/stock-card/export`)).toEqual({ type: 'Sale', lang: 'ar' });

    api.on(`POST ${API}/medicines/m1/stock-card/export`, () => ({ status: 422, body: { code: 'INVENTORY.EXPORT_TOO_LARGE' } }));
    await userEvent.click(button('تنزيل ملف CSV'));
    expect(await screen.findByRole('alert')).toHaveTextContent('اختر فترة أقصر');
    click.mockRestore();
  });
});

describe('batches', () => {
  // US-04-01-AC1, US-04-01-AC4, US-04-01-AC5
  it('are listed with why they may not be sold, first those with stock', async () => {
    api.on(`GET ${API}/batches`, () => page([{ ...batch, id: 'x2', batchNumber: 'CD2', onHand: 15, sellable: 0, ineligibleReason: 'DoNotSellWindow' }, batch]));
    openAs(`${PAGE}/batches`, keeper);
    const rows = within(await screen.findByRole('table', { name: 'Batches' })).getAllByRole('row');
    expect(cells(rows[0])).toEqual(['Batch', 'Medicine', 'Expiry date', 'Status', 'On hand', 'Reserved', 'Sellable']);
    expect(cells(rows[1]).filter((_, i) => i !== 1)).toEqual(['CD2', '31/08/2027', 'Too close to expiry to sell', '15', '0', '0']);
    expect(lastQuery(`GET ${API}/batches`)).toEqual({ onlyWithStock: 'true' });
    expect(screen.queryByLabelText('Supplier')).not.toBeInTheDocument(); // may not see suppliers

    await userEvent.type(screen.getByLabelText('Batch number starts with'), 'cd');
    await waitFor(() => expect(lastQuery(`GET ${API}/batches`)).toEqual({ batchNumber: 'cd', onlyWithStock: 'true' }));
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Empty');
    await waitFor(() => expect(lastQuery(`GET ${API}/batches`)).toEqual({ batchNumber: 'cd', status: 'Depleted', onlyWithStock: 'false' }));
  });

  // US-04-01-AC2, US-04-01-AC5
  it('have a page with quantities, last movements and, where sent, costs', async () => {
    api.on(`GET ${API}/batches/x1`, () => ({ body: { ...batch, onHand: 97, sellable: 97, movements: [sale, movement], unitCost: 2.5, onHandValue: 242.5 }, etag: '"1"' }));
    openAs(`${PAGE}/batches/x1`, manager);
    expect(await screen.findByRole('heading', { level: 1, name: 'Batch AB1' })).toBeInTheDocument();
    const fact = (label: string) => screen.getByText(label, { selector: 'dt' }).nextElementSibling;
    expect(fact('On hand')).toHaveTextContent('97');
    expect(fact('Value')).toHaveTextContent('EGP 242.50');
    expect(fact('Own price of a pack')).toHaveTextContent('None');
    expect(within(screen.getByRole('table', { name: 'Last movements' })).getAllByRole('row')).toHaveLength(3);
    // US-04-14-AC2
    expect(screen.queryByRole('button', { name: 'Correct number or expiry' })).not.toBeInTheDocument();
    expect(screen.getByText(/reclassification adjustment/)).toBeInTheDocument();
  });

  // US-04-14-AC1, US-04-14-AC2, US-04-14-AC5
  it('are corrected with a reason and the ETag', async () => {
    api.on(`GET ${API}/batches/x1`, () => ({ body: batch, etag: '"1"' }));
    const patch = `PATCH ${API}/batches/x1/metadata`;
    openAs(`${PAGE}/batches/x1`, keeper);
    await userEvent.click(await screen.findByRole('button', { name: 'Correct number or expiry' }));
    const expiry = dialog().getByLabelText('Expiry date');
    expect(expiry).toHaveValue('08/2027');
    await userEvent.clear(expiry);
    await userEvent.type(expiry, '30/02/2027');
    await userEvent.type(dialog().getByLabelText('Reason'), 'Typo');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText('Enter a valid expiry date.')).toBeInTheDocument();
    expect(dialog().getByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    expect(api.sent(patch)).toHaveLength(0);

    await userEvent.clear(expiry);
    await userEvent.type(expiry, '9/27');
    await userEvent.type(dialog().getByLabelText('Reason'), ' at receiving');
    api.on(patch, () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { expiryDate: ['INVENTORY.EXPIRY_DATE_INVALID'] } } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText('Enter a valid expiry date.')).toBeInTheDocument();
    api.on(patch, () => ({ status: 409, body: { code: 'INVENTORY.BATCH_METADATA_LOCKED' } })); // sold meanwhile
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/reclassification adjustment/)).toBeInTheDocument();

    api.on(patch, () => ({ body: { ...batch, expiryDate: '2027-09-30' }, etag: '"2"' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('30/09/2027')).toBeInTheDocument();
    expect(screen.getByText('Saved.')).toBeInTheDocument();
    expect(api.sent(patch).at(-1)).toMatchObject({ body: { batchNumber: 'AB1', expiry: '09/2027', reason: 'Typo at receiving' } });
    expect(api.sent(patch).at(-1)!.headers.get('If-Match')).toBe('"1"');
  });

  // US-04-14-AC7
  it('are sent to a stock adjustment when an expired one would be sellable again', async () => {
    api.on(`GET ${API}/batches/x1`, () => ({ body: { ...batch, expiryDate: '2026-01-31', ineligibleReason: 'Expired' }, etag: '"1"' }));
    api.on(`PATCH ${API}/batches/x1/metadata`, () => ({ status: 409, body: { code: 'INVENTORY.EXPIRED_BATCH_NEEDS_ADJUSTMENT' } }));
    openAs(`${PAGE}/batches/x1`, keeper);
    await userEvent.click(await screen.findByRole('button', { name: 'Correct number or expiry' }));
    expect(dialog().getByText(/needs approval, so it is entered as a stock adjustment/)).toBeInTheDocument();
    await userEvent.clear(dialog().getByLabelText('Expiry date'));
    await userEvent.type(dialog().getByLabelText('Expiry date'), '09/2031');
    await userEvent.type(dialog().getByLabelText('Reason'), 'Typo at receiving');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/Enter it as a stock adjustment, with the correction/)).toBeInTheDocument();
  });

  // US-04-14-AC3, US-04-14-AC5
  it('get their own price, and lose it when the field is left empty', async () => {
    let etag = 1;
    api.on(`GET ${API}/batches/x1`, () => ({ body: batch, etag: `"${etag}"` }));
    const put = `PUT ${API}/batches/x1/selling-price-override`;
    api.on(put, ({ headers, body }) => {
      if (headers.get('If-Match') !== `"${etag}"`) return { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } };
      return { body: { ...batch, ...(body as object) }, etag: `"${++etag}"` };
    });
    openAs(`${PAGE}/batches/x1`, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Set own price' }));
    etag = 5; // somebody else was faster
    await userEvent.type(dialog().getByLabelText('Price of a pack'), '٩٥٫٥');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(dialog().getByLabelText('Price of a pack')).toHaveValue(''));
    await userEvent.type(dialog().getByLabelText('Price of a pack'), '95.5');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(api.sent(put).at(-1)!.body).toEqual({ sellingPriceOverride: '95.5' });

    await userEvent.click(button('Set own price'));
    await userEvent.clear(dialog().getByLabelText('Price of a pack'));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent(put).at(-1)!.body).toEqual({ sellingPriceOverride: null }));
  });

  // US-04-14-AC4
  it('offer the price only with both permissions', async () => {
    api.on(`GET ${API}/batches/x1`, () => ({ body: batch, etag: '"1"' }));
    openAs(`${PAGE}/batches/x1`, keeper);
    expect(await screen.findByRole('button', { name: 'Correct number or expiry' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Set own price' })).not.toBeInTheDocument();
  });
});

describe('low stock and levels', () => {
  const low: LowStock = { medicine: panadol, sellable: 18, minQuantity: 30, maxQuantity: 120, suggestedQuantity: 102, suggestedPacks: 6, lowStockSince: '2026-12-24T08:00:00Z' };
  const settings = `GET ${API}/reorder-settings`;
  const put = `PUT ${API}/reorder-settings/m1`;

  // US-04-16-AC6
  it('lists what to order; without a maximum there is no suggestion', async () => {
    const byDefault = { ...low, medicine: { ...panadol, id: 'm2', tradeNameEn: 'Brufen', tradeNameAr: null }, maxQuantity: null, suggestedQuantity: null, suggestedPacks: null, lowStockSince: null };
    api.on(`GET ${API}/low-stock`, () => ({ body: { items: [low, byDefault] } }));
    openAs(`${PAGE}/low-stock`, cashier);
    const rows = within(await screen.findByRole('table', { name: 'Low stock' })).getAllByRole('row');
    expect(cells(rows[1]).slice(1)).toEqual(['18', '30', '120', '102', '6', '24/12/2026 10:00 AM']);
    expect(cells(rows[2])).toEqual(['Brufen', '18', '30', '—', '—', '—', 'Just now']);
    expect(screen.queryByRole('button', { name: /Change levels/ })).not.toBeInTheDocument(); // US-04-16-AC7
  });

  // US-04-16-AC1
  it('changes the levels of a low medicine, starting from the present ones', async () => {
    let items = [low];
    api.on(`GET ${API}/low-stock`, () => ({ body: { items } }));
    api.on(settings, () => page([setting]));
    api.on(put, () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { minQuantity: ['INVENTORY.REORDER_SETTING_INVALID'] } } }));
    openAs(`${PAGE}/low-stock`, keeper);
    await userEvent.click(await screen.findByRole('button', { name: 'Change levels of Panadol Extra' }));
    const minimum = await screen.findByLabelText('Minimum (units)');
    expect(lastQuery(settings)).toEqual({ medicineId: 'm1' });
    expect(minimum).toHaveValue('30');
    await userEvent.clear(minimum);
    await userEvent.type(minimum, '150');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText(/the maximum above the minimum/)).toBeInTheDocument();
    await userEvent.clear(minimum);
    await userEvent.type(minimum, '١٥');
    items = [];
    api.on(put, () => ({ body: setting }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('No medicine is below its minimum.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(api.sent(put).at(-1)!.body).toEqual({ minQuantity: 15, maxQuantity: 120, isActive: true });
    expect(api.sent(put).at(-1)!.headers.get('If-Match')).toBe('"7"');
  });

  // US-04-16-AC1
  it('gives a medicine its first levels', async () => {
    api.on(settings, () => page([]));
    api.on(put, () => ({ body: setting }));
    openAs(`${PAGE}/reorder-settings`, keeper);
    await screen.findByText('No medicine has levels yet.');
    await userEvent.click(button('Set levels'));
    await userEvent.type(dialog().getByRole('combobox', { name: 'Medicine' }), 'pana');
    await userEvent.click(await screen.findByRole('option', { name: /Panadol Extra/ }));
    await userEvent.type(await screen.findByLabelText('Minimum (units)'), '30');
    await userEvent.type(screen.getByLabelText('Maximum (units)'), '120');
    await userEvent.click(screen.getByLabelText('Watch this medicine'));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent(put).at(-1)!.body).toEqual({ minQuantity: 30, maxQuantity: 120, isActive: false });
    expect(api.sent(put).at(-1)!.headers.has('If-Match')).toBe(false);
  });

  // US-04-16-AC1: the server wants the version of a setting that this dialog has never seen
  it('offers to load the levels that somebody else created meanwhile', async () => {
    let items: ReorderSetting[] = [];
    api.on(settings, () => page(items));
    api.on(put, ({ headers }) => (headers.has('If-Match') ? { body: setting } : { status: 428, body: { code: 'COMMON.PRECONDITION_REQUIRED' } }));
    openAs(`${PAGE}/reorder-settings`, keeper);
    await screen.findByText('No medicine has levels yet.');
    await userEvent.click(button('Set levels'));
    await userEvent.type(dialog().getByRole('combobox', { name: 'Medicine' }), 'pana');
    await userEvent.click(await screen.findByRole('option', { name: /Panadol Extra/ }));
    await userEvent.type(await screen.findByLabelText('Minimum (units)'), '5');
    await userEvent.type(screen.getByLabelText('Maximum (units)'), '50');
    items = [setting];
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.getByLabelText('Minimum (units)')).toHaveValue('30'));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent(put).at(-1)!.headers.get('If-Match')).toBe('"7"');
  });

  // US-04-16-AC7
  it('shows the levels without any action to those who may not change them', async () => {
    api.on(settings, () => page([{ ...setting, isActive: false }]));
    openAs(`${PAGE}/reorder-settings`, cashier);
    expect(cells(await screen.findByRole('row', { name: /Panadol/ })).slice(1, 5)).toEqual(['30', '120', '20', 'No']);
    expect(screen.queryByRole('button', { name: /levels/i })).not.toBeInTheDocument();
  });

  // FR-04-045, validation rules of US-04-16
  it('imports a file, or names every wrong row', async () => {
    api.on(settings, () => page([setting]));
    const post = `POST ${API}/reorder-settings/import`;
    api.on(post, () => ({
      status: 422,
      body: { code: 'INVENTORY.IMPORT_VALIDATION_FAILED', totalErrorCount: 7, rowErrors: [{ row: 2, column: 'minQuantity', code: 'INVENTORY.REORDER_SETTING_INVALID' }, { row: 3, column: 'medicineCode', code: 'COMMON.NOT_FOUND' }] },
    }));
    openAs(`${PAGE}/reorder-settings`, keeper);
    await userEvent.click(await screen.findByRole('button', { name: 'Import levels' }));
    const file = new File(['medicineCode,minQuantity,maxQuantity\nX,1,2'], 'levels.csv', { type: 'text/csv' });
    await userEvent.upload(dialog().getByLabelText('Choose a file'), file);
    const rows = within(await dialog().findByRole('table', { name: 'Rows to correct' })).getAllByRole('row');
    expect(cells(rows[2])).toEqual(['3', 'medicineCode', 'The record was not found.']);
    expect(dialog().getByText('The first 2 of 7 mistakes:')).toBeInTheDocument();
    expect(dialog().getByRole('alert')).toHaveTextContent('Nothing was imported');

    const before = api.sent(settings).length;
    api.on(post, () => ({ body: { imported: 41 } }));
    await userEvent.upload(dialog().getByLabelText('Choose a file'), file);
    expect(await dialog().findByText('Medicines with new levels: 41')).toBeInTheDocument();
    expect(dialog().queryByRole('table')).not.toBeInTheDocument();
    expect(((api.sent(post).at(-1)!.body as FormData).get('file') as File).name).toBe('levels.csv');
    await waitFor(() => expect(api.sent(settings).length).toBeGreaterThan(before));
  });
});

describe('quarantine', () => {
  const URL = `${API}/batches/x1`;
  const pharmacist = { permissions: [`${I}stock.read`, `${I}batches.read`, `${I}batches.quarantine`] };
  const blocked: Batch = { ...batch, status: 'Quarantined', ineligibleReason: 'Quarantined', sellable: 0, quarantineReason: 'Cloudy suspension', quarantinedAt: '2026-12-28T08:00:00Z', quarantinedBy: 'u1', recallReference: 'RC-2026-14' };

  // US-04-17-AC1, US-04-17-AC2, US-04-17-AC6
  it('blocks a batch with a reason and releases it again', async () => {
    api.on(`GET ${URL}`, () => ({ body: { ...batch, reserved: 4 }, etag: '"1"' }));
    api.on(`POST ${URL}/quarantine`, () => ({ body: blocked, etag: '"2"' }));
    api.on(`POST ${URL}/release`, () => ({ body: { ...batch, status: 'Expired', ineligibleReason: 'Expired' }, etag: '"3"' }));
    openAs(`${PAGE}/batches/x1`, pharmacist);
    await userEvent.click(await screen.findByRole('button', { name: 'Put in quarantine' }));
    expect(dialog().getByText(/held by a draft return/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Reason'), 'short');
    await userEvent.click(dialog().getByRole('button', { name: 'Block the batch' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Reason'), ' but now long enough');
    await userEvent.type(dialog().getByLabelText('Recall reference'), 'RC-2026-14');
    await userEvent.click(dialog().getByRole('button', { name: 'Block the batch' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent(`POST ${URL}/quarantine`)[0].body).toEqual({ reason: 'short but now long enough', recallReference: 'RC-2026-14' });
    expect(screen.getByText('Cloudy suspension')).toBeInTheDocument();
    expect(screen.getByText('RC-2026-14')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Put in quarantine' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Recall this number' })).not.toBeInTheDocument(); // US-04-17-AC5

    await userEvent.click(button('Release from quarantine'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Laboratory result is good');
    await userEvent.click(dialog().getByRole('button', { name: 'Release from quarantine' }));
    expect(await screen.findByRole('button', { name: 'Put in quarantine' })).toBeInTheDocument();
    expect(screen.getByText('Expired')).toBeInTheDocument();
  });

  // US-04-17-AC4
  it('recalls the number in all branches and shows where it is', async () => {
    api.on(`GET ${URL}`, () => ({ body: batch, etag: '"1"' }));
    const recalled = (branchName: string, batchId: string, onHand: number, wasQuarantined = false) => ({ branchId: 'b', branchName, batchId, expiryDate: '2027-08-31', onHand, reserved: 0, wasQuarantined });
    api.on('POST /inventory/recalls', () => ({ body: { medicineId: 'm1', batchNumber: 'AB1', batches: [recalled('Main', 'x1', 100), recalled('Giza', 'x9', 4, true)] } }));
    openAs(`${PAGE}/batches/x1`, { ...pharmacist, allBranches: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Recall this number' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Letter of the health authority');
    await userEvent.click(dialog().getByRole('button', { name: 'Block everywhere' }));
    const rows = within(await dialog().findByRole('table', { name: 'Blocked batches' })).getAllByRole('row');
    expect(cells(rows[1])).toEqual(['Main', '31/08/2027', '100', '0', 'Not blocked']);
    expect(cells(rows[2])).toEqual(['Giza', '31/08/2027', '4', '0', 'Already in quarantine']);
    const request = api.sent('POST /inventory/recalls')[0];
    expect(request.body).toEqual({ medicineId: 'm1', batchNumber: 'AB1', reason: 'Letter of the health authority', recallReference: null });
    expect(request.headers.get('Idempotency-Key')).toMatch(/^[\w-]{36}$/);
    api.on(`GET ${URL}`, () => ({ body: blocked, etag: '"2"' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Close' }));
    expect(await screen.findByRole('button', { name: 'Release from quarantine' })).toBeInTheDocument();
  });

  it('is not offered without the permission', async () => {
    api.on(`GET ${URL}`, () => ({ body: blocked, etag: '"1"' }));
    openAs(`${PAGE}/batches/x1`, { ...keeper, allBranches: true });
    expect(await screen.findByText('Cloudy suspension')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /quarantine|recall/i })).not.toBeInTheDocument();
  });
});

describe('reconciliation', () => {
  const RUNS = '/inventory/reconciliation-runs';
  const run: ReconciliationRun = { id: 'r1', businessDate: '2026-12-25', runAt: '2026-12-24T23:30:00Z', requestedBy: null, batchesChecked: 812, openFindings: 0, newFindings: 0 };
  const finding: Finding = { id: 'f1', branchId: 'b1', batchId: 'x1', batchNumber: 'AB1', checkCode: 'ON_HAND_SUM', expectedValue: '50', actualValue: '51', firstDetectedAt: '2026-12-24T23:30:00Z', resolvedAt: null };

  // US-04-18-AC1, US-04-18-AC2, US-04-18-AC4, US-04-18-AC6
  it('runs on demand and shows what it found', async () => {
    api.on(`GET ${RUNS}`, () => page([run]));
    api.on(`POST ${RUNS}`, () => ({ status: 409, body: { code: 'INVENTORY.INVALID_STATE_TRANSITION' } }));
    api.on(`GET ${RUNS}/r2/findings`, () => ({ body: { items: [finding, { ...finding, id: 'f2', checkCode: 'STATUS_DERIVATION', expectedValue: 'Expired', actualValue: 'Active' }] } }));
    openAs('/stock/reconciliation', { ...manager, allBranches: true });
    expect(cells((await screen.findAllByRole('row'))[1])).toEqual(['25/12/2026 01:30 AM', '25/12/2026', 'Every night', '812', '0', '0']);
    await userEvent.click(button('Check now'));
    expect(await screen.findByRole('alert')).toBeInTheDocument(); // another one is running
    api.on(`POST ${RUNS}`, () => ({ status: 201, body: { ...run, id: 'r2' } }));
    await userEvent.click(button('Check now'));
    const rows = within(await screen.findByRole('table', { name: 'Differences found' })).getAllByRole('row');
    expect(cells(rows[1])).toEqual(['AB1', 'On hand is not the sum of the movements', '50', '51', '25/12/2026 01:30 AM', 'Not yet']);
    expect(cells(rows[2]).slice(2, 4)).toEqual(['Expired', 'In stock']);
    expect(within(rows[1]).getByRole('link', { name: 'AB1' })).toHaveAttribute('href', `${PAGE}/batches/x1`);
  });

  // US-04-18-AC7
  it('is only read by a user of some branches', async () => {
    api.on(`GET ${RUNS}`, () => page([run]));
    openAs('/stock/reconciliation', manager);
    await screen.findByRole('table');
    expect(screen.queryByRole('button', { name: 'Check now' })).not.toBeInTheDocument();
  });
});

// US-04-07-AC5, US-04-01-AC6, US-04-08-AC5, US-04-18-AC7
it('the menu and the pages follow the permissions', async () => {
  openAs(`${PAGE}/batches`, cashier);
  const menu = within(await screen.findByRole('navigation', { name: 'Main menu' }));
  expect(menu.getByRole('heading', { name: 'Stock' })).toBeInTheDocument();
  expect(menu.getByRole('link', { name: 'Stock levels' })).toBeInTheDocument();
  expect(menu.getByRole('link', { name: 'Low stock' })).toBeInTheDocument();
  for (const name of ['Batches', 'Reorder levels', 'Stock reconciliation']) expect(menu.queryByRole('link', { name })).not.toBeInTheDocument();
  expect(api.requests.filter((r) => r.name.includes('/inventory/'))).toEqual([]);
});
