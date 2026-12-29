import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '../../i18n';
import { api, openAs, stubApi } from '../../test/app';
import { prescriptionKey } from '../prescriptions/prescriptions';
import type { Invoice, Sale, SaleLine, SaleListItem } from './sales';

stubApi();

const SALES = '/branches/b1/sales';
const PAGE = '/b/b1/sales';
const reader = ['sales.sales.read'];

// The worked example of SPEC-06 §7.2.
const line = (values: Partial<SaleLine>): SaleLine => ({
  id: 'l1', lineNumber: 1, cartLine: 0, medicineId: 'm1', medicineNameEn: 'Medicine A', medicineNameAr: 'دواء أ', unit: 'Pack', packSize: 10, baseUnitNameEn: 'tablet', baseUnitNameAr: 'قرص', quantity: 2, quantityBaseUnits: 20,
  unitPrice: 85.5, grossAmount: 171, lineDiscountAmount: 17.1, invoiceDiscountShare: 5.97, netAmount: 147.93, taxRatePercent: 0, taxAmount: 0, totalAmount: 147.93, returnedQuantityBaseUnits: 0, prescription: null, batchReason: null,
  batches: [{ id: 'a1', batchNumber: 'B1', expiryDate: '2027-01-31', quantityBaseUnits: 12 }, { id: 'a2', batchNumber: 'B2', expiryDate: '2027-04-30', quantityBaseUnits: 8 }], ...values,
});
const sale: Sale = {
  id: 's1', invoiceNumber: 'CAI01-INV-2026-000123', status: 'Completed', businessDate: '2026-11-09', completedAt: '2026-11-09T12:30:00Z', cashierUserId: 'u1', cashierName: 'منى عادل', cashSessionId: 'c1', pricesIncludeTax: false,
  grossAmount: 274.73, lineDiscountTotal: 17.1, invoiceDiscountAmount: 10, netAmount: 247.63, taxAmount: 13.96, totalAmount: 261.59, changeAmount: 38.41, discountPercent: 10, discountReason: 'عميل دائم', void: null, patient: null, returns: [],
  lines: [
    line({}),
    line({ id: 'l2', medicineNameEn: 'Medicine B', medicineNameAr: null, unit: 'BaseUnit', packSize: 20, quantity: 7, quantityBaseUnits: 7, unitPrice: 6, grossAmount: 42, lineDiscountAmount: 0, invoiceDiscountShare: 1.63, netAmount: 40.37, taxRatePercent: 14, taxAmount: 5.65, totalAmount: 46.02, batches: [] }),
    line({ id: 'l3', medicineNameEn: 'Medicine C', medicineNameAr: null, quantity: 5, quantityBaseUnits: 50, unitPrice: 12.345, grossAmount: 61.73, lineDiscountAmount: 0, invoiceDiscountShare: 2.4, netAmount: 59.33, taxRatePercent: 14, taxAmount: 8.31, totalAmount: 67.64, batches: [] }),
  ],
  payments: [
    { id: 'p1', method: 'Card', amount: 100, tenderedAmount: null, changeAmount: null, terminalReference: 'A1B2C3D4', cardLast4: '4242' },
    { id: 'p2', method: 'Cash', amount: 161.59, tenderedAmount: 200, changeAmount: 38.41, terminalReference: null, cardLast4: null },
  ],
  prints: [{ copyNumber: 0, format: 'Thermal80mm', language: 'ar', printedAt: '2026-11-09T12:30:05Z' }],
};
const invoice = (values: Partial<Invoice> = {}): Invoice => ({
  copyNumber: 1, isCopy: true, printedAt: '2026-11-10T08:00:00Z', format: 'Thermal80mm', language: 'ar', timeZone: 'Africa/Cairo', footer: 'شكرًا لزيارتكم',
  seller: { nameAr: 'صيدلية النور', nameEn: 'Al-Nour Pharmacy', legalName: null, taxRegistrationNumber: '123456789', commercialRegistrationNumber: null, branchNameAr: 'الفرع الرئيسي', branchNameEn: 'Main branch', addressLine: '12 شارع التحرير', city: 'القاهرة', phone: '0223456789' },
  sale: { ...sale, payments: [{ ...sale.payments[0], terminalReference: 'C3D4' }, sale.payments[1]] },
  taxes: [{ ratePercent: 14, netAmount: 99.7, taxAmount: 13.96 }, { ratePercent: 0, netAmount: 147.93, taxAmount: 0 }],
  ...values,
});
const item: SaleListItem = { ...sale, paymentMethods: ['Card', 'Cash'] };

beforeEach(() => {
  vi.stubGlobal('print', vi.fn());
  api.on(`GET ${SALES}`, () => ({ body: { items: [item], page: 1, pageSize: 25, totalCount: 60 } }));
  api.on(`GET ${SALES}/s1`, () => ({ body: sale }));
});
const paper = (name: string) => screen.findByRole('article', { name, hidden: true });

describe('sales history', () => {
  // US-06-18-AC1, AC2, TS-06-104, TS-06-105
  it('filters by number, days, cashier, method and status, page by page', async () => {
    api.on('GET /users', () => ({ body: { items: [{ id: 'u1', fullName: 'منى عادل' }], page: 1, pageSize: 100, totalCount: 1 } }));
    openAs(PAGE, { permissions: [...reader, 'identity.users.read'] });
    expect(await screen.findByRole('link', { name: 'CAI01-INV-2026-000123' })).toHaveAttribute('href', `${PAGE}/s1`);
    expect(screen.getByRole('row', { name: /000123/ })).toHaveTextContent('Card + Cash');
    await userEvent.click(screen.getByRole('button', { name: 'Next' }));
    await userEvent.selectOptions(screen.getByLabelText('Paid with'), 'Card');
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Completed');
    await userEvent.selectOptions(await screen.findByLabelText('Cashier'), 'u1');
    await userEvent.type(screen.getByLabelText('Invoice number or its last digits'), '000123');
    await waitFor(() => expect(Object.fromEntries(api.sent(`GET ${SALES}`).at(-1)!.url.searchParams)).toEqual({ paymentMethod: 'Card', status: 'Completed', cashierUserId: 'u1', invoiceNumber: '000123' }));
  });

  // US-06-18-AC1
  it('finds a number that was typed with Arabic digits', async () => {
    openAs(PAGE, { permissions: reader });
    await userEvent.type(await screen.findByLabelText('Invoice number or its last digits'), '٠٠٠١٢٣');
    await waitFor(() => expect(api.sent(`GET ${SALES}`).at(-1)!.url.searchParams.get('invoiceNumber')).toBe('000123'));
  });

  // US-06-18-AC4
  it('says when the period is not possible', async () => {
    api.on(`GET ${SALES}`, () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { from: ['COMMON.DATE_RANGE_INVALID'] } } }));
    openAs(`${PAGE}?from=2024-01-01&to=2026-01-01`, { permissions: reader });
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });

  // US-06-18-AC3, TS-06-106
  it('shows batches, payments and prints, and costs only when the server sends them', async () => {
    const app = openAs(`${PAGE}/s1`, { permissions: reader });
    const lines = within(await screen.findByRole('table', { name: 'Items' }));
    expect(lines.getByRole('row', { name: /Medicine A/ })).toHaveTextContent('B1 · 01/2027 · 12 tablet');
    expect(screen.getByRole('table', { name: 'Payments' })).toHaveTextContent('A1B2C3D4');
    expect(screen.getByRole('table', { name: 'Prints' })).toHaveTextContent('Original');
    expect(screen.queryByText('Gross profit')).not.toBeInTheDocument();
    app.unmount();
    api.on(`GET ${SALES}/s1`, () => ({ body: { ...sale, cogs: 127, grossProfit: 120.63, lines: sale.lines.map((l) => ({ ...l, cogs: 127, grossProfit: 20.93 })) } }));
    openAs(`${PAGE}/s1`, { permissions: [...reader, 'sales.sales.read-cost'] });
    expect(await screen.findByText('EGP 120.63')).toBeInTheDocument();
    expect(screen.getAllByText('EGP 20.93')).toHaveLength(3);
  });
});

describe('printed invoice', () => {
  // US-06-16-AC3, US-06-17-AC1, TS-06-097
  it('has all amounts of the sale in Arabic and the number of the copy, also from an English interface', async () => {
    api.on(`POST ${SALES}/s1/prints`, () => ({ status: 201, body: invoice() }));
    openAs(`${PAGE}/s1`, { permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: 'Print a copy' }));
    const page = await paper('فاتورة بيع');
    await waitFor(() => expect(print).toHaveBeenCalledOnce());
    expect(page).toHaveAttribute('dir', 'rtl');
    expect(page).toHaveAttribute('lang', 'ar');
    const text = page.textContent;
    for (const part of [
      'صيدلية النور', 'الفرع الرئيسي', '12 شارع التحرير، القاهرة', '0223456789', '123456789', 'نسخة 1', 'CAI01-INV-2026-000123', '09/11/2026', 'منى عادل',
      '85.50', '171.00', '17.10', '12.345', '61.73', '274.73', '27.10', '247.63', 'ضريبة 14%', '13.96', 'ضريبة 0%', '261.59', '…C3D4', '100.00', '161.59', '200.00', '38.41', 'شكرًا لزيارتكم',
    ]) expect(text, part).toContain(part);
    expect(text).not.toContain('A1B2C3D4');
    expect(text).not.toContain('4242');
    expect(document.documentElement.dataset.paper).toBe('Thermal80mm');
  });

  // FR-10-044: only the files of the interface are there, and only in its language
  it('loads its texts in the language of the paper before it prints', async () => {
    for (const lng of ['ar', 'en']) i18n.removeResourceBundle(lng, 'invoice');
    api.on(`POST ${SALES}/s1/prints`, () => ({ status: 201, body: invoice() }));
    openAs(`${PAGE}/s1`, { permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: 'Print a copy' }));
    expect(await paper('فاتورة بيع')).toHaveTextContent('ضريبة 14%');
    await waitFor(() => expect(print).toHaveBeenCalledOnce());
  });

  // US-06-16-AC2, TS-06-096
  it('is printed in English on A4 when that is chosen', async () => {
    api.on(`POST ${SALES}/s1/prints`, ({ body }) => ({ status: 201, body: invoice({ ...(body as object), copyNumber: 2, footer: '' }) }));
    openAs(`${PAGE}/s1`, { permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: 'Choose paper and language' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.selectOptions(dialog.getByLabelText('Paper'), 'A4');
    await userEvent.selectOptions(dialog.getByLabelText('Language'), 'en');
    await userEvent.click(dialog.getByRole('button', { name: 'Print' }));
    const page = await paper('Sales invoice');
    expect(api.sent(`POST ${SALES}/s1/prints`)[0].body).toEqual({ format: 'A4', language: 'en' });
    expect(page).toHaveAttribute('dir', 'ltr');
    expect(page).toHaveTextContent('COPY 2');
    expect(page).toHaveTextContent('Al-Nour Pharmacy');
    expect(page).toHaveTextContent('EGP 261.59');
    expect(within(page).getAllByRole('row', { hidden: true })).toHaveLength(4);
  });

  // US-06-16-AC4, TS-06-098
  it('of a voided sale has the banner with the date', async () => {
    api.on(`POST ${SALES}/s1/prints`, () => ({ status: 201, body: invoice({ copyNumber: 0, sale: { ...invoice().sale, status: 'Voided', void: { voidedAt: '2026-11-09T14:00:00Z', reason: 'خطأ' } } }) }));
    openAs(`${PAGE}/s1`, { permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: 'Print a copy' }));
    const page = await paper('فاتورة بيع');
    expect(page).toHaveTextContent('ملغاة 09/11/2026');
    expect(page).toHaveTextContent('نسخة');
  });
});

describe('patient and prescription', () => {
  const dispensed = { ...sale, patient: { id: 'p1', fullName: 'Mona Adel' }, lines: [line({ prescription: { itemId: 'i1', prescriptionNumber: 'CAI01-RX-2026-000007', remainingBaseUnits: 10 } }), line({ id: 'l9', prescription: { itemId: 'i1', prescriptionNumber: 'CAI01-RX-2026-000007', remainingBaseUnits: 10 } }), line({ id: 'l4', medicineNameEn: 'Medicine D', medicineNameAr: null, prescription: { itemId: 'i2', prescriptionNumber: 'CAI01-RX-2026-000007', remainingBaseUnits: 0 } })] };

  // US-06-25-AC1, US-06-27-AC1, AC2, FR-06-062: the name only, and what can still be collected, once for each item
  it('are on the invoice', async () => {
    api.on(`GET ${SALES}/s1`, () => ({ body: dispensed }));
    api.on(`POST ${SALES}/s1/prints`, () => ({ status: 201, body: invoice({ language: 'en', sale: dispensed }) }));
    openAs(`${PAGE}/s1`, { permissions: [...reader, 'patients.profiles.read'] });
    expect(await screen.findByRole('link', { name: 'Mona Adel' })).toHaveAttribute('href', '/patients/p1');
    await userEvent.click(screen.getByRole('button', { name: 'Print a copy' }));
    const page = await paper('Sales invoice');
    expect(page).toHaveTextContent('PatientMona Adel');
    expect(page).toHaveTextContent('PrescriptionCAI01-RX-2026-000007');
    expect(page.textContent).toMatch(/Remaining to dispenseMedicine A10 tablet(?!.*Remaining)/);
    expect(within(page).getAllByText('10')).toHaveLength(1);
  });
});

describe('voiding a sale', () => {
  const seller = [...reader, 'sales.pos.sell'];
  const dialog = () => within(screen.getByRole('dialog'));
  const HASH = 'ef'.repeat(32);

  // US-06-20-AC1
  it('asks for a reason and shows the voided sale', async () => {
    api.on(`POST ${SALES}/s1/void`, () => {
      api.on(`GET ${SALES}/s1`, () => ({ body: { ...sale, status: 'Voided', void: { voidedAt: '2026-11-09T14:00:00Z', reason: 'Wrong customer cart' } } }));
      return { body: sale };
    });
    const { queries } = openAs(`${PAGE}/s1`, { permissions: [...seller, 'sales.sales.void'] });
    queries.setQueryData(prescriptionKey('b1', 'rx1'), { data: { status: 'FullyDispensed' }, etag: '1' });
    await userEvent.click(await screen.findByRole('button', { name: 'Void the sale' }));
    expect(dialog().getByText(/Reverse it on the card terminal/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Reason'), 'short');
    await userEvent.click(dialog().getByRole('button', { name: 'Void the sale' }));
    expect(api.sent(`POST ${SALES}/s1/void`)).toHaveLength(0);
    await userEvent.type(dialog().getByLabelText('Reason'), ' - wrong customer cart');
    await userEvent.click(dialog().getByRole('button', { name: 'Void the sale' }));
    expect(await screen.findByText('The sale was voided.')).toBeInTheDocument();
    expect(api.sent(`POST ${SALES}/s1/void`)[0].body).toEqual({ reason: 'short - wrong customer cart', overrideId: null });
    expect(queries.getQueryState(prescriptionKey('b1', 'rx1'))!.isInvalidated).toBe(true); // more remains to be dispensed again
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Void the sale' })).not.toBeInTheDocument());
  });

  // US-06-20-AC6
  it('needs the approval of a manager without the permission, and says why it is not possible', async () => {
    api.on(`POST ${SALES}/s1/void`, ({ body }) =>
      (body as { overrideId: string | null }).overrideId
        ? { status: 409, body: { code: 'SALES.SALE_NOT_VOIDABLE', reason: 'CashSessionClosed' } }
        : { status: 403, body: { code: 'IDENTITY.PERMISSION_DENIED', requiredOverride: { permission: 'sales.sales.void', contextType: 'SaleVoid', contextHash: HASH } } },
    );
    api.on('POST /branches/b1/auth/override', () => ({ body: { managerOverrideId: 'o1', expiresAt: '2030-01-01T00:00:00Z', overridingUser: { fullName: 'Manager' } } }));
    openAs(`${PAGE}/s1`, { permissions: seller });
    await userEvent.click(await screen.findByRole('button', { name: 'Void the sale' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Wrong customer cart');
    await userEvent.click(dialog().getByRole('button', { name: 'Void the sale' }));
    await userEvent.type(await screen.findByLabelText("Approver's e-mail"), 'boss@example.eg');
    await userEvent.type(dialog().getByLabelText("Approver's password"), 'secret-1');
    await userEvent.click(dialog().getByRole('button', { name: 'Approve' }));
    expect(await dialog().findByText('The cash session of the sale is closed.')).toBeInTheDocument();
    expect(api.sent('POST /branches/b1/auth/override')[0].body).toMatchObject({ permission: 'sales.sales.void', contextType: 'SaleVoid', contextHash: HASH });
    expect(api.sent(`POST ${SALES}/s1/void`)[1].body).toEqual({ reason: 'Wrong customer cart', overrideId: 'o1' });
  });
});
