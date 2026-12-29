import { act, createEvent, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../api/client';
import { cartKey, forgetCarts, newCart, type PosMedicine } from '../../stores/cart';
import { api, openAs, stubApi } from '../../test/app';
import type { Invoice, Sale } from '../sales/sales';
import { isRefusal, piastres, settle, type Quote } from './pos';
import { createScanReader } from './scanner';

stubApi();

const cashier = ['sales.pos.sell', 'sales.sales.read', 'sales.discounts.apply', 'sales.cash-sessions.open-close'];
const POS = '/branches/b1/pos';
const SALES = '/branches/b1/sales';
const CART = cartKey('u1', 'b1');
const session = { id: 'c1', userId: 'u1', userName: 'منى عادل', status: 'Open', openedAt: '2026-12-24T08:00:00Z', openingBusinessDate: '2026-12-24', openingFloat: 500 };
const panadol: PosMedicine = {
  id: 'm1', code: 'M1', tradeNameEn: 'Panadol 500mg', tradeNameAr: 'بنادول', strengthText: '500 mg', dosageFormNameEn: 'Tablet', dosageFormNameAr: 'قرص', packSize: 10, allowSplitPack: true, baseUnitNameEn: 'tablet', baseUnitNameAr: 'قرص',
  packPrice: 85.5, baseUnitPrice: 8.55, taxRatePercent: 0, requiresPrescription: false, isControlled: false, sellableQuantity: 25, nearestExpiry: '2027-01-31',
};
const extra: PosMedicine = { ...panadol, id: 'm2', code: 'M2', tradeNameEn: 'Panadol Extra', tradeNameAr: null, allowSplitPack: false, sellableQuantity: 0, nearestExpiry: null, requiresPrescription: true };
const CODE = '6221234567891';

type SaleBody = { cartId: string; cashSessionId: string; expectedTotal: number; payments: Record<string, unknown>[]; lines: { medicineId: string; unit: string; quantity: number; discount: { type: string; value: string } | null }[]; overrideId: string | null; approvedDiscountPercent: number | null; discountReason: string | null };
/** The sales the server recorded, by Idempotency-Key, and what goes wrong on the way back. */
let server: { sales: Map<string, { body: string; sale: Sale }>; price: number; limit: number; approved: boolean; warnings: string[]; sellable: number | null; answer: null | 'lost' | 'gateway' | { status: number; code: string } };

const amountsOf = (body: SaleBody) => {
  const gross = body.lines.reduce((sum, l) => sum + (l.unit === 'Pack' ? server.price : server.price / 10) * l.quantity, 0);
  const percent = Math.max(0, ...body.lines.map((l) => Number(l.discount?.value ?? 0)));
  return { gross, percent, total: Math.round(gross * (100 - percent)) / 100 };
};
const quoteOf = (body: SaleBody): Quote => {
  const { gross, percent, total } = amountsOf(body);
  return {
    pricesIncludeTax: false, grossAmount: gross, lineDiscountTotal: gross - total, invoiceDiscountAmount: 0, netAmount: total, taxAmount: 0, totalAmount: total, discountPercent: percent, discountLimitPercent: server.limit,
    lines: body.lines.map((l, i) => ({ cartLine: i, unit: l.unit as 'Pack', quantity: l.quantity, unitPrice: l.unit === 'Pack' ? server.price : server.price / 10, grossAmount: 0, lineDiscountAmount: 0, totalAmount: ((l.unit === 'Pack' ? server.price : server.price / 10) * l.quantity * (100 - Number(l.discount?.value ?? 0))) / 100 })),
    requiredOverride: percent > server.limit && !(server.approved && body.overrideId) ? { permission: 'sales.discounts.override', contextType: 'DiscountAboveLimit', approvedDiscountPercent: percent, contextHash: 'ab'.repeat(32) } : null,
    warnings: server.warnings,
    shortages: server.sellable === null ? [] : [{ cartLine: 0, medicineId: body.lines[0].medicineId, requested: 30, sellable: server.sellable }],
  };
};
const saleOf = (body: SaleBody, number: number): Sale => ({
  id: `s${number}`, invoiceNumber: `CAI01-INV-2026-00000${number}`, status: 'Completed', businessDate: '2026-12-24', completedAt: '2026-12-24T10:00:00Z', cashierUserId: 'u1', cashierName: 'منى عادل', cashSessionId: 'c1', pricesIncludeTax: false,
  grossAmount: body.expectedTotal, lineDiscountTotal: 0, invoiceDiscountAmount: 0, netAmount: body.expectedTotal, taxAmount: 0, totalAmount: body.expectedTotal, changeAmount: 38.41, discountPercent: 0, discountReason: null, void: null, patient: null, lines: [], payments: [], returns: [], prints: [],
});
const printed = (sale: Sale): Invoice => ({
  copyNumber: 0, isCopy: false, printedAt: '2026-12-24T10:00:01Z', format: 'Thermal80mm', language: 'ar', timeZone: 'Africa/Cairo', footer: '', sale, taxes: [],
  seller: { nameAr: 'صيدلية النور', nameEn: null, legalName: null, taxRegistrationNumber: null, commercialRegistrationNumber: null, branchNameAr: 'الفرع الرئيسي', branchNameEn: null, addressLine: null, city: null, phone: null },
});

beforeEach(() => {
  localStorage.removeItem(CART);
  forgetCarts();
  vi.stubGlobal('print', vi.fn());
  server = { sales: new Map(), price: 85.5, limit: 5, approved: false, warnings: [], sellable: null, answer: null };
  api.on('GET /branches/b1/cash-sessions/current', () => ({ body: session }));
  api.on('GET /branches/b1/settings', () => ({ body: { items: [{ key: 'AutoPrintReceipt', value: false }] } }));
  api.on(`GET ${POS}/medicines/search`, ({ url }) => ({ body: { items: 'panadol'.startsWith(url.searchParams.get('q')!.toLowerCase()) ? [panadol, extra] : [] } }));
  api.on(`GET ${POS}/medicines/by-barcode/${CODE}`, () => ({ body: panadol }));
  api.on(`GET ${POS}/medicines/by-barcode/9990001112223`, () => ({ status: 404, body: { code: 'SALES.BARCODE_NOT_FOUND' } }));
  api.on(`POST ${POS}/quote`, ({ body }) => ({ body: quoteOf(body as SaleBody) }));
  api.on(`POST ${SALES}`, ({ headers, body }) => {
    const [key, sent, { answer }] = [headers.get('Idempotency-Key')!, body as SaleBody, server];
    if (typeof answer === 'object' && answer) return { status: answer.status, body: { code: answer.code } };
    const known = server.sales.get(key);
    if (known && known.body !== JSON.stringify(sent)) return { status: 422, body: { code: 'COMMON.IDEMPOTENCY_KEY_REUSED' } };
    if (!known) {
      if (amountsOf(sent).total !== sent.expectedTotal) return { status: 409, body: { code: 'SALES.PRICE_MISMATCH', quote: quoteOf(sent) } };
      server.sales.set(key, { body: JSON.stringify(sent), sale: saleOf(sent, server.sales.size + 1) });
    }
    if (answer === 'lost') throw new TypeError('Failed to fetch');
    if (answer === 'gateway') return { status: 502 };
    return { status: 201, body: server.sales.get(key)!.sale };
  });
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const search = () => screen.getByRole('combobox', { name: 'Scan or search a medicine' });
const line = (name = /Panadol 500mg/) => within(screen.getByRole('group', { name }));
const quantity = () => line().getByRole<HTMLInputElement>('textbox', { name: /Quantity/ });
const dialog = () => within(screen.getByRole('dialog'));
const press = (key: string) => fireEvent.keyDown(document.activeElement ?? document.body, { key });
const sent = () => api.sent(`POST ${SALES}`);
const keysSent = () => sent().map((r) => r.headers.get('Idempotency-Key'));

const openPos = async (permissions = cashier, language: 'ar' | 'en' = 'en') => {
  const app = openAs('/b/b1/pos', { permissions }, language);
  await screen.findByRole('combobox', { name: /Scan or search|امسح الباركود/ });
  return app;
};
/** A scanner types into whatever has the focus and presses Enter, a key every 5 ms by its own clock, however busy this computer is. */
const scan = async (code: string) => {
  const target = document.activeElement ?? document.body;
  const start = new Event('clock').timeStamp; // the clock of keyboard events
  const lookups = () => api.requests.filter((r) => r.url.pathname.includes('by-barcode')).length;
  const before = lookups();
  const accepted = !screen.queryByRole('dialog') && !search().hasAttribute('disabled');
  [...code, 'Enter'].forEach((key, i) => {
    const event = createEvent.keyDown(target, { key });
    Object.defineProperty(event, 'timeStamp', { value: start + i * 5 });
    fireEvent(target, event);
    if (key !== 'Enter' && target instanceof HTMLInputElement) fireEvent.change(target, { target: { value: target.value + key } });
  });
  if (accepted) await waitFor(() => expect(lookups()).toBe(before + 1));
  await act(() => new Promise((resolve) => setTimeout(resolve, 20)));
};
/** Tests type as fast as a scanner; a person needs longer before Enter. */
const pause = () => act(() => new Promise((resolve) => setTimeout(resolve, 60)));
const enter = async () => {
  await pause();
  await userEvent.keyboard('{Enter}');
};
const waitForTotal = (total: string) => waitFor(() => {
  const status = within(screen.getByRole('complementary', { name: 'Totals' })).getByRole('status');
  expect(status).toHaveTextContent(total);
  expect(status.parentElement!.tagName).toBe('DD'); // the entry of the list keeps its own role
  expect(button('Payment (F9)')).toBeEnabled();
});
/** One pack in the cart and the payment open. */
const readyToPay = async () => {
  await scan(CODE);
  await waitForTotal('EGP 85.50');
  press('F9');
};
const payCash = async (amount = '100') => {
  await userEvent.type(dialog().getByLabelText('Cash from the customer (EGP)'), amount);
  await enter();
};

describe('explicit batch', () => {
  const batch = (values: object) => ({ id: 'b1', batchNumber: 'B1', expiryDate: '2027-01-31', status: 'Active', onHand: 50, reserved: 0, sellable: 50, ineligibleReason: null, sellingPriceOverride: null, ...values });
  const pharmacist = [...cashier, 'inventory.batches.override-fefo', 'inventory.batches.read'];
  const BATCHES = 'GET /branches/b1/inventory/batches';
  beforeEach(() => api.on(BATCHES, () => ({
    body: { items: [batch({ id: 'b0', batchNumber: 'B0', expiryDate: '2026-01-31', sellable: 0, ineligibleReason: 'Expired' }), batch({}), batch({ id: 'b2', batchNumber: 'B2', expiryDate: '2027-04-30' })], page: 1, pageSize: 100, totalCount: 3 },
  })));

  // US-06-15-AC1, US-06-15-AC2, US-06-15-AC5
  it('sells the picked batch with its reason, and offers none that may not be sold', async () => {
    await openPos(pharmacist);
    await scan(CODE);
    await userEvent.click(button('Choose the batch of Panadol 500mg'));
    expect(await dialog().findByRole('radio', { name: /B0.*Expired/ })).toBeDisabled();
    expect(dialog().getByRole('radio', { name: /B1.*expires first/ })).toBeEnabled();
    expect(api.sent(BATCHES)[0].url.searchParams.get('medicineId')).toBe('m1');
    await userEvent.click(dialog().getByRole('radio', { name: /B2/ }));
    await userEvent.click(dialog().getByRole('button', { name: 'Sell this batch' }));
    expect(dialog().getByLabelText('Reason')).toHaveAccessibleDescription('Enter 5 to 250 characters.');
    await userEvent.type(dialog().getByLabelText('Reason'), 'Customer box from shelf');
    await userEvent.click(dialog().getByRole('button', { name: 'Sell this batch' }));
    expect(line().getByText('Customer box from shelf')).toBeInTheDocument();
    await waitForTotal('EGP 85.50');
    press('F9');
    await payCash();
    await screen.findByText('Sale recorded.');
    expect((sent()[0].body as SaleBody).lines).toEqual([expect.objectContaining({ explicitBatchId: 'b2', batchReason: 'Customer box from shelf' })]);
  });

  // US-06-15-AC2
  it('says why the server refuses the batch, and goes back to the first one', async () => {
    await openPos(pharmacist);
    await scan(CODE);
    await userEvent.click(button('Choose the batch of Panadol 500mg'));
    await userEvent.click(await dialog().findByRole('radio', { name: /B2/ }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Customer box');
    api.on(`POST ${POS}/quote`, ({ body }) => ((body as { lines: { explicitBatchId?: string }[] }).lines[0].explicitBatchId
      ? { status: 422, body: { code: 'INVENTORY.BATCH_NOT_SELLABLE', reason: 'Quarantined', batchId: 'b2', errors: { 'lines[0].explicitBatchId': ['INVENTORY.BATCH_NOT_SELLABLE'] } } }
      : { body: quoteOf(body as SaleBody) }));
    await userEvent.click(dialog().getByRole('button', { name: 'Sell this batch' }));
    expect(await line().findByText('This batch is in quarantine. Choose another one.')).toBeInTheDocument();
    await userEvent.click(button('Choose the batch of Panadol 500mg'));
    await userEvent.click(await dialog().findByRole('button', { name: 'Back to the batch that expires first' }));
    await waitForTotal('EGP 85.50');
  });

  // US-06-15-AC4
  it('is not offered to a cashier', async () => {
    await openPos();
    await scan(CODE);
    expect(screen.queryByRole('button', { name: /^Choose the batch/ })).not.toBeInTheDocument();
  });
});

describe('scanner', () => {
  // US-06-02-AC1, AC2, TS-06-009
  it('knows a scanner by its speed', () => {
    const type = (code: string, interval: number) => {
      const read = createScanReader();
      let time = 1000;
      let found: string | undefined;
      for (const key of [...code, 'Enter']) found = read(key, (time += interval)).code;
      return found;
    };
    expect(type(CODE, 5)).toBe(CODE);
    expect(type(CODE, 50)).toBe(CODE);
    expect(type('123456', 150)).toBeUndefined();
    expect(type('12345', 5)).toBeUndefined();
  });

  it('begins a new code after a pause', () => {
    const read = createScanReader();
    read('7', 0);
    [...CODE].forEach((key, i) => read(key, 500 + i * 5));
    expect(read('Enter', 500 + CODE.length * 5).code).toBe(CODE);
  });
});

describe('selling', () => {
  // US-06-02-AC1, TS-06-008
  it('adds a scanned medicine and counts the second scan, wherever the focus is', async () => {
    await openPos();
    await scan(CODE);
    expect(quantity().value).toBe('1');
    act(() => quantity().focus());
    await scan(CODE);
    await waitFor(() => expect(quantity().value).toBe('2'));
    expect(screen.getAllByRole('group')).toHaveLength(1);
    await waitForTotal('EGP 171.00');
  });

  // US-06-02-AC2
  it('takes slow typing with Enter as a quantity and not as a barcode', async () => {
    await openPos();
    await scan(CODE);
    const input = quantity();
    act(() => input.focus());
    for (const [i, key] of [...'000002'].entries()) {
      await new Promise((resolve) => setTimeout(resolve, 60));
      fireEvent.keyDown(input, { key });
      if (i === 5) fireEvent.change(input, { target: { value: '2' } });
    }
    await new Promise((resolve) => setTimeout(resolve, 60));
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(quantity().value).toBe('2');
    expect(api.requests.filter((r) => r.url.pathname.includes('by-barcode'))).toHaveLength(1);
    expect(search()).toHaveFocus();
  });

  // US-06-02-AC3, TS-06-010
  it('reports an unknown barcode, keeps the cart and searches for it', async () => {
    await openPos();
    await scan(CODE);
    await scan('9990001112223');
    expect(await screen.findByText(/No medicine has the barcode 9990001112223/)).toBeInTheDocument();
    expect(search()).toHaveValue('9990001112223');
    expect(screen.getAllByRole('group')).toHaveLength(1);
    expect(screen.queryByRole('button', { name: 'Link the barcode to a medicine' })).not.toBeInTheDocument();
  });

  // US-06-02-AC3
  it('links an unknown barcode for users who may change medicines and sells it', async () => {
    api.on('GET /catalog/medicines/search', () => ({ body: { items: [{ id: 'm1', tradeNameEn: 'Panadol 500mg', tradeNameAr: null, strengthText: null, dosageForm: { en: 'Tablet', ar: null } }] } }));
    api.on('POST /catalog/medicines/m1/barcodes', () => {
      api.on(`GET ${POS}/medicines/by-barcode/9990001112223`, () => ({ body: panadol }));
      return { status: 201, body: {} };
    });
    await openPos([...cashier, 'catalog.medicines.update']);
    await scan('9990001112223');
    await userEvent.click(await screen.findByRole('button', { name: 'Link the barcode to a medicine' }));
    await userEvent.type(dialog().getByRole('combobox', { name: 'Medicine' }), 'pana');
    await userEvent.click(await dialog().findByRole('option', { name: /Panadol 500mg/ }));
    await userEvent.click(dialog().getByRole('button', { name: 'Link' }));
    expect(await screen.findByRole('group', { name: /Panadol 500mg/ })).toBeInTheDocument();
    expect(api.sent('POST /catalog/medicines/m1/barcodes')[0].body).toEqual({ code: '9990001112223', format: 'Gtin' });
  });

  // US-06-01-AC1, AC3, TS-06-003
  it('shows price, stock, expiry and class in the search and adds only what is in stock', async () => {
    await openPos();
    await userEvent.type(search(), 'pana');
    const [first, second] = await within(await screen.findByRole('listbox')).findAllByRole('option');
    expect(first).toHaveTextContent('EGP 85.50');
    expect(first).toHaveTextContent('2 packs + 5 units');
    expect(first).toHaveTextContent('01/2027');
    expect(second).toHaveTextContent('Out of stock');
    expect(second).toHaveTextContent('Prescription only');
    expect(second).toHaveAttribute('aria-disabled', 'true');
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(screen.queryByRole('group')).not.toBeInTheDocument();
    await userEvent.keyboard('{ArrowUp}{Enter}');
    expect(quantity().value).toBe('1');
    expect(search()).toHaveValue('');
    expect(search()).toHaveFocus();
  });

  // US-06-01-AC5: shown, never chosen for the user
  it('shows linked alternatives in stock when a medicine is out of stock', async () => {
    await openPos();
    api.on('GET /branches/b1/pos/medicines/m2/alternatives', () => ({ body: { items: [panadol], disclaimer: '' } }));
    await userEvent.type(search(), 'pana');
    await within(await screen.findByRole('listbox')).findAllByRole('option');
    await userEvent.keyboard('{ArrowDown}{Enter}');
    expect(await screen.findByText('Alternatives in stock')).toBeInTheDocument();
    expect(screen.getByText(/The pharmacist decides/)).toBeInTheDocument();
    expect(screen.queryByRole('group')).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Add Panadol 500mg to the sale' }));
    expect(await screen.findByRole('group', { name: /Panadol 500mg/ })).toBeInTheDocument();
    expect(screen.queryByText('Alternatives in stock')).not.toBeInTheDocument();
  });

  // US-06-03-AC1, AC2, AC3
  it('changes unit and quantity within what is possible', async () => {
    await openPos();
    await scan(CODE);
    await userEvent.selectOptions(line().getByRole('combobox', { name: /Unit/ }), 'tablet');
    expect(quantity().value).toBe('10');
    await userEvent.selectOptions(line().getByRole('combobox', { name: /Unit/ }), 'Pack');
    fireEvent.change(quantity(), { target: { value: '2.5' } });
    expect(line().getByRole('alert')).toHaveTextContent('The quantity is not valid.');
    fireEvent.blur(quantity());
    expect(quantity().value).toBe('1');
    fireEvent.change(quantity(), { target: { value: '3' } });
    expect(quantity().value).toBe('2');
    expect(screen.getByText(/Only 2 packs \+ 5 units available/)).toBeInTheDocument();
  });

  // US-06-03-AC5, US-06-04-AC3, TS-06-017
  it('shows the amounts of the server again after every change', async () => {
    await openPos();
    await scan(CODE);
    await waitForTotal('EGP 85.50');
    act(() => quantity().focus());
    await userEvent.keyboard('{ArrowUp}');
    expect(button('Payment (F9)')).toBeDisabled(); // the total is not known yet
    await waitForTotal('EGP 171.00');
    await userEvent.click(line().getByRole('button', { name: /Remove/ }));
    expect(screen.getByText('The cart is empty. Scan the first item.')).toBeInTheDocument();
    expect(button('Payment (F9)')).toBeDisabled();
  });

  // US-06-08-AC4
  it('asks to open a cash session first', async () => {
    let open = false;
    api.on('GET /branches/b1/cash-sessions/current', () => (open ? { body: session } : { status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    api.on('POST /branches/b1/cash-sessions', () => {
      open = true;
      return { status: 201, body: session };
    });
    openAs('/b/b1/pos', { permissions: cashier });
    await userEvent.type(await screen.findByLabelText(/Opening cash/), '500{Enter}');
    expect(await screen.findByRole('combobox', { name: 'Scan or search a medicine' })).toBeInTheDocument();
  });

  // US-06-01-AC6
  it('is closed to users who may not sell', async () => {
    openAs('/b/b1/pos', { permissions: ['sales.sales.read'] });
    await screen.findByRole('link', { name: 'Sales' });
    expect(screen.queryByRole('link', { name: 'Point of sale' })).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: /medicine/ })).not.toBeInTheDocument();
  });

  // US-06-04-AC4
  it('says in the line what cannot be sold', async () => {
    api.on(`POST ${POS}/quote`, () => ({ status: 422, body: { code: 'SALES.MEDICINE_NOT_SELLABLE', errors: { 'lines[0].medicineId': ['SALES.MEDICINE_NOT_SELLABLE'] } } }));
    await openPos();
    await scan(CODE);
    expect(await line().findByRole('alert')).toHaveTextContent('This medicine cannot be sold.');
    expect(button('Payment (F9)')).toBeDisabled();
  });

  it('does not take money for what needs a prescription or is no longer there', async () => {
    server.warnings = ['SALES.PRESCRIPTION_REQUIRED'];
    server.sellable = 5;
    await openPos();
    await scan(CODE);
    expect(await screen.findByText('This medicine is sold only with a prescription.')).toBeInTheDocument();
    expect(line().getByRole('alert')).toHaveTextContent('Only 5 units available.');
    press('F9');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('discounts', () => {
  const discount = async (percent: string) => {
    await scan(CODE);
    await userEvent.click(line().getByRole('button', { name: /Discount on/ }));
    await userEvent.type(dialog().getByLabelText('Value'), percent);
    await enter();
  };

  // US-06-06-AC6
  it('are hidden from users who may not give any', async () => {
    await openPos(cashier.filter((p) => p !== 'sales.discounts.apply'));
    await scan(CODE);
    expect(screen.queryByRole('button', { name: /Discount/ })).not.toBeInTheDocument();
    press('F8');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  // US-06-06-AC1, AC3
  it('within the limit need no approval', async () => {
    await openPos();
    await discount('5');
    await waitForTotal('EGP 81.23');
    expect(line().getByRole('button', { name: /Discount on/ })).toHaveTextContent('Discount 5%');
  });

  it('have at most 100% and 2 decimals', async () => {
    await openPos();
    await discount('100.5');
    expect(await dialog().findByText('The discount is not valid.')).toBeInTheDocument();
  });

  // US-06-06-AC4, US-06-07-AC1, AC2
  it('above the limit need a manager, whose password is not kept', async () => {
    api.on('POST /branches/b1/auth/override', () => {
      server.approved = true;
      return { body: { managerOverrideId: 'o1', expiresAt: new Date(Date.now() + 120_000).toISOString(), overridingUser: { id: 'u2', fullName: 'Karim Hassan' } } };
    });
    await openPos();
    await discount('10');
    await userEvent.click(await screen.findByRole('button', { name: 'Ask a manager to approve' }));
    expect(button('Payment (F9)')).toBeDisabled();
    await userEvent.type(dialog().getByLabelText("Manager's e-mail"), 'karim@example.eg');
    await userEvent.type(dialog().getByLabelText("Manager's password"), 'Secret-Pass-1');
    await userEvent.type(dialog().getByLabelText('Reason for the discount'), 'Loyal customer');
    await enter();
    expect(await screen.findByText('Karim Hassan approved a discount of up to 10%.')).toBeInTheDocument();
    expect(api.sent('POST /branches/b1/auth/override')[0].body).toEqual({
      overriderEmail: 'karim@example.eg', password: 'Secret-Pass-1', reason: 'Loyal customer', permission: 'sales.discounts.override', contextType: 'DiscountAboveLimit', contextHash: 'ab'.repeat(32),
    });
    expect(JSON.stringify({ ...localStorage })).not.toContain('Secret-Pass-1');
    await waitForTotal('EGP 76.95');
    press('F9');
    await payCash();
    await screen.findByText('Sale recorded.');
    expect(sent()[0].body).toMatchObject({ overrideId: 'o1', approvedDiscountPercent: 10, discountReason: 'Loyal customer' });
  });

  // US-06-07-AC5
  it('stay blocked when the manager is refused', async () => {
    api.on('POST /branches/b1/auth/override', () => ({ status: 403, body: { code: 'IDENTITY.OVERRIDE_DENIED' } }));
    await openPos();
    await discount('10');
    await userEvent.click(await screen.findByRole('button', { name: 'Ask a manager to approve' }));
    await userEvent.type(dialog().getByLabelText("Manager's e-mail"), 'x@example.eg');
    await userEvent.type(dialog().getByLabelText("Manager's password"), 'wrong');
    await userEvent.type(dialog().getByLabelText('Reason for the discount'), 'Because');
    await enter();
    expect(await dialog().findByRole('alert')).toHaveTextContent('Not approved.');
    expect(button('Payment (F9)')).toBeDisabled();
  });
});

describe('payment', () => {
  // US-06-13-AC1, AC2, AC3, AC4, AC5
  it('settles cash and cards in whole piastres', () => {
    const card = { amount: '100.00', reference: 'A1B2C3D4', last4: '4242' };
    expect([piastres('261.59'), piastres('261.5'), piastres('7'), piastres('1.234'), piastres(''), piastres('-1')]).toEqual([26159, 26150, 700, null, null, null]);
    expect(settle(26159, '300', [])).toEqual({ due: 26159, change: 3841, problem: null, ready: true });
    expect(settle(26159, '200', [card])).toEqual({ due: 16159, change: 3841, problem: null, ready: true });
    expect(settle(26159, '150', [card])).toMatchObject({ change: -1159, ready: false });
    expect(settle(26159, '', [{ ...card, amount: '300' }])).toMatchObject({ problem: 'SALES.PAYMENT_EXCEEDS_TOTAL', ready: false });
    expect(settle(26159, '', [{ ...card, amount: '261.59', reference: '' }])).toMatchObject({ problem: null, ready: false });
    expect(settle(26159, '5', [{ ...card, amount: '261.59' }])).toMatchObject({ problem: 'SALES.PAYMENT_NOT_NEEDED', ready: false });
    expect(settle(0, '', [])).toMatchObject({ ready: true });
  });

  // US-06-13-AC1, US-06-12-AC1, NFR-06-009: the whole sale with scanner and keyboard
  it('completes a cash sale with the keyboard and starts the next one', async () => {
    await openPos();
    await readyToPay();
    await userEvent.keyboard('100');
    expect(dialog().getByText('EGP 14.50')).toBeInTheDocument();
    await userEvent.keyboard('{Enter}');
    const done = within(await screen.findByRole('region', { name: 'Sale recorded.' }));
    expect(done.getByRole('link', { name: 'CAI01-INV-2026-000001' })).toHaveAttribute('href', '/b/b1/sales/s1');
    expect(done.getByText('EGP 38.41').closest('dd')).toHaveClass('text-5xl');
    expect(sent()[0].body).toMatchObject({ cashSessionId: 'c1', lines: [{ medicineId: 'm1', unit: 'Pack', quantity: 1 }], payments: [{ method: 'Cash', tenderedAmount: '100.00' }], expectedTotal: 85.5 });
    expect(screen.queryByRole('group')).not.toBeInTheDocument();
    await waitFor(() => expect(search()).toHaveFocus());
    expect(print).not.toHaveBeenCalled(); // AutoPrintReceipt is off
    await scan(CODE);
    expect(screen.queryByText('Sale recorded.')).not.toBeInTheDocument();
  });

  // US-06-13-AC2, AC5, AC6
  it('takes cards only with the reference of the terminal, at most three', async () => {
    await openPos();
    await readyToPay();
    await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    expect(dialog().getByLabelText('Amount (EGP)')).toHaveValue('85.50');
    expect(dialog().getByRole('button', { name: 'Complete the sale' })).toBeDisabled();
    await userEvent.clear(dialog().getByLabelText('Amount (EGP)'));
    await userEvent.type(dialog().getByLabelText('Amount (EGP)'), '50');
    await userEvent.type(dialog().getByLabelText('Terminal reference'), 'A1B2C3D4');
    await userEvent.type(dialog().getByLabelText('Last 4 digits (optional)'), '4242');
    expect(dialog().getByText('EGP 35.50')).toBeInTheDocument();
    await payCash('40');
    await screen.findByText('Sale recorded.');
    expect((sent()[0].body as SaleBody).payments).toEqual([{ method: 'Card', amount: '50.00', terminalReference: 'A1B2C3D4', cardLast4: '4242' }, { method: 'Cash', tenderedAmount: '40.00' }]);
    await readyToPay();
    for (let i = 0; i < 3; i++) await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    expect(dialog().queryByRole('button', { name: 'Add a card' })).not.toBeInTheDocument();
  });

  // US-06-12-AC4
  it('shows the new total when a price has changed and sells after a second confirmation with a new key', async () => {
    await openPos();
    await readyToPay();
    server.price = 90;
    await payCash();
    expect(await dialog().findByText(/The price has changed/)).toBeInTheDocument();
    expect(await dialog().findByText('EGP 90.00')).toBeInTheDocument();
    expect(server.sales.size).toBe(0);
    await waitFor(() => expect(dialog().getByRole('button', { name: 'Complete the sale' })).toBeEnabled());
    await userEvent.click(dialog().getByRole('button', { name: 'Complete the sale' }));
    await screen.findByText('Sale recorded.');
    expect(new Set(keysSent()).size).toBe(2);
  });

  // US-06-13-AC5, CS-09
  it('says to reverse the card when the server refuses the sale', async () => {
    server.answer = { status: 409, code: 'INVENTORY.INSUFFICIENT_STOCK' };
    await openPos();
    await readyToPay();
    await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    await userEvent.type(dialog().getByLabelText('Terminal reference'), 'A1B2C3D4');
    await enter();
    expect(await screen.findByText(/reverse the card transaction on the terminal/)).toBeInTheDocument();
    expect(screen.getByText('There is not enough stock.')).toBeInTheDocument();
    expect(quantity()).toBeEnabled(); // nothing was recorded, so the cart can be changed
  });

  // US-06-13-AC5, CS-09
  it('still says to reverse the card when the cash session was closed meanwhile', async () => {
    server.answer = { status: 409, code: 'SALES.CASH_SESSION_NOT_OPEN' };
    await openPos();
    await readyToPay();
    await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    await userEvent.type(dialog().getByLabelText('Terminal reference'), 'A1B2C3D4');
    api.on('GET /branches/b1/cash-sessions/current', () => ({ status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    await enter();
    expect(await screen.findByRole('button', { name: 'Open the session' })).toBeInTheDocument();
    expect(screen.getByText(/reverse the card transaction on the terminal/)).toBeInTheDocument();
  });

  // US-06-13-AC5, CS-09
  it('still says to reverse the card when the customer leaves and the cart is emptied', async () => {
    server.answer = { status: 409, code: 'INVENTORY.INSUFFICIENT_STOCK' };
    await openPos();
    await readyToPay();
    await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    await userEvent.type(dialog().getByLabelText('Terminal reference'), 'A1B2C3D4');
    await enter();
    await screen.findByText(/reverse the card transaction on the terminal/);
    await userEvent.click(button('Empty the cart'));
    await userEvent.click(dialog().getByRole('button', { name: 'Empty the cart' }));
    await waitFor(() => expect(screen.queryByRole('group')).not.toBeInTheDocument());
    expect(screen.getByText(/reverse the card transaction on the terminal/)).toBeInTheDocument();
    // The next sale ends it.
    server.answer = null;
    await readyToPay();
    await payCash();
    await screen.findByText('Sale recorded.');
    expect(screen.queryByText(/reverse the card transaction on the terminal/)).not.toBeInTheDocument();
  });

  // US-06-13: the customer's card was already charged, so its reference must not be lost
  it('stays open with what was typed while the price cannot be calculated', async () => {
    await openPos();
    await readyToPay();
    await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    await userEvent.type(dialog().getByLabelText('Terminal reference'), 'A1B2C3D4');
    const calculated = api.handlers[`POST ${POS}/quote`];
    api.on(`POST ${POS}/quote`, () => ({ status: 409, body: { code: 'COMMON.TRANSIENT_CONFLICT' } }));
    // The same cart was changed in another window.
    const cart = JSON.parse(localStorage.getItem(CART)!) as { lines: { quantity: number }[] };
    cart.lines[0].quantity = 2;
    localStorage.setItem(CART, JSON.stringify(cart));
    fireEvent(window, new StorageEvent('storage', { key: CART }));
    expect(await dialog().findByText(/The total could not be calculated/)).toBeInTheDocument();
    expect(dialog().getByLabelText('Terminal reference')).toHaveValue('A1B2C3D4');
    expect(dialog().getByRole('button', { name: 'Complete the sale' })).toBeDisabled();
    expect(dialog().queryByText('EGP 85.50')).not.toBeInTheDocument(); // the total of the earlier cart
    api.on(`POST ${POS}/quote`, calculated);
    await userEvent.click(dialog().getByRole('button', { name: 'Try again' }));
    expect(await dialog().findAllByText('EGP 171.00')).toHaveLength(1);
    expect(dialog().getByLabelText('Terminal reference')).toHaveValue('A1B2C3D4');
    expect(sent()).toHaveLength(0);
    await userEvent.type(dialog().getByLabelText('Cash from the customer (EGP)'), '85.5');
    await userEvent.click(dialog().getByRole('button', { name: 'Complete the sale' }));
    await screen.findByText('Sale recorded.');
    expect((sent()[0].body as SaleBody).payments).toEqual([{ method: 'Card', amount: '85.50', terminalReference: 'A1B2C3D4', cardLast4: null }, { method: 'Cash', tenderedAmount: '85.50' }]);
  });

  it('says when something in the cart must be settled before it can be paid', async () => {
    await openPos();
    await readyToPay();
    server.warnings = ['SALES.PRESCRIPTION_REQUIRED'];
    const cart = JSON.parse(localStorage.getItem(CART)!) as { lines: { quantity: number }[] };
    cart.lines[0].quantity = 2;
    localStorage.setItem(CART, JSON.stringify(cart));
    fireEvent(window, new StorageEvent('storage', { key: CART }));
    expect(await dialog().findByText(/Something in the cart must be settled first/)).toBeInTheDocument();
    expect(dialog().getByRole('button', { name: 'Complete the sale' })).toBeDisabled();
  });

  // US-06-02 edge case
  it('ignores the scanner while the payment is open', async () => {
    await openPos();
    await readyToPay();
    await userEvent.keyboard('100');
    await pause();
    await scan(CODE);
    expect(dialog().getByText('The scan was ignored. Finish this step first.')).toBeInTheDocument();
    expect(dialog().getByLabelText('Cash from the customer (EGP)')).toHaveValue('100');
    await userEvent.click(dialog().getByRole('button', { name: 'Back to the cart' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(quantity().value).toBe('1');
  });
});

describe('a sale whose answer never arrived', () => {
  const unknown = 'It is not known whether the last sale was recorded';

  // US-06-14-AC2, AC7, TS-06-087
  it('is repeated with the same key and the same body, and recorded once', async () => {
    server.answer = 'lost';
    await openPos();
    await readyToPay();
    await payCash();
    expect(await screen.findByText(unknown)).toBeInTheDocument();
    await userEvent.click(button('Check again and complete')); // still no connection
    await waitFor(() => expect(sent()).toHaveLength(2));
    server.answer = null;
    await userEvent.click(await screen.findByRole('button', { name: 'Check again and complete' }));
    expect(await screen.findByText('Sale recorded.')).toBeInTheDocument();
    expect(new Set(keysSent()).size).toBe(1);
    expect(new Set(sent().map((r) => JSON.stringify(r.body))).size).toBe(1);
    expect(server.sales.size).toBe(1);
    expect(screen.queryByRole('group')).not.toBeInTheDocument();
  });

  // US-06-14-AC7: nothing may turn it into another sale while its result is unknown
  it('locks the cart until the result is known, also for the scanner and the keys', async () => {
    server.answer = 'gateway';
    await openPos();
    await readyToPay();
    await payCash();
    await screen.findByText(unknown);
    expect(quantity()).toBeDisabled();
    expect(search()).toBeDisabled();
    expect(button('Payment (F9)')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Empty the cart' })).not.toBeInTheDocument();
    await scan(CODE);
    press('F9');
    press('F8');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(quantity().value).toBe('1');
  });

  // US-06-14-AC7, US-06-03-AC4
  it('is still repeated with the same key after the page was loaded again', async () => {
    server.answer = 'lost';
    const app = await openPos();
    await readyToPay();
    await payCash();
    await screen.findByText(unknown);
    app.unmount();
    // Only what the browser stored is left.
    const stored = localStorage.getItem(CART)!;
    forgetCarts();
    localStorage.setItem(CART, stored);
    server.answer = null;
    await openPos();
    await userEvent.click(await screen.findByRole('button', { name: 'Check again and complete' }));
    expect(await screen.findByText('Sale recorded.')).toBeInTheDocument();
    expect(new Set(keysSent()).size).toBe(1);
    expect(server.sales.size).toBe(1);
  });

  // US-06-14-AC7
  it('can be repeated after the cash session was closed', async () => {
    server.answer = 'lost';
    const app = await openPos();
    await readyToPay();
    await payCash();
    await screen.findByText(unknown);
    app.unmount();
    api.on('GET /branches/b1/cash-sessions/current', () => ({ status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    openAs('/b/b1/pos', { permissions: cashier });
    server.answer = null;
    api.on(`GET ${SALES}/s1`, () => ({ body: [...server.sales.values()][0].sale }));
    await userEvent.click(await screen.findByRole('button', { name: 'Check again and complete' }));
    expect(await screen.findByRole('heading', { name: 'CAI01-INV-2026-000001' })).toBeInTheDocument();
    expect(new Set(keysSent()).size).toBe(1);
  });

  it('unlocks the cart when the server refuses the repeated sale, and a changed cart has a new key', async () => {
    await openPos();
    await readyToPay();
    api.handlers[`POST ${SALES}`] = ((handler) => (request) => {
      if (sent().length === 1) throw new TypeError('lost before it reached the server');
      if (sent().length === 2) return { status: 409, body: { code: 'INVENTORY.INSUFFICIENT_STOCK' } };
      return handler(request);
    })(api.handlers[`POST ${SALES}`]);
    await payCash();
    await userEvent.click(await screen.findByRole('button', { name: 'Check again and complete' }));
    await waitFor(() => expect(quantity()).toBeEnabled());
    fireEvent.change(quantity(), { target: { value: '2' } });
    await waitForTotal('EGP 171.00');
    press('F9');
    await payCash('200');
    await screen.findByText('Sale recorded.');
    const [first, second, third] = keysSent();
    expect(second).toBe(first);
    expect(third).not.toBe(first);
    expect(server.sales.size).toBe(1);
  });

  it('keeps the key when the server was only busy', async () => {
    server.answer = { status: 503, code: 'COMMON.LOCK_TIMEOUT' };
    await openPos();
    await readyToPay();
    await payCash();
    await waitFor(() => expect(quantity()).toBeEnabled());
    server.answer = null;
    await waitForTotal('EGP 85.50');
    press('F9');
    await payCash();
    await screen.findByText('Sale recorded.');
    expect(new Set(keysSent()).size).toBe(1);
  });

  it('can be given up, which empties the cart', async () => {
    server.answer = 'lost';
    await openPos();
    await readyToPay();
    await payCash();
    await userEvent.click(await screen.findByRole('button', { name: 'Give up this sale' }));
    expect(dialog().getByText(/First look in the sales history/)).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Give up this sale' }));
    await waitFor(() => expect(search()).toBeEnabled());
    expect(screen.queryByRole('group')).not.toBeInTheDocument();
  });

  // US-06-13-AC5, CS-09
  it('names the card when a sale paid by card is given up', async () => {
    server.answer = 'lost';
    await openPos();
    await readyToPay();
    await userEvent.click(dialog().getByRole('button', { name: 'Add a card' }));
    await userEvent.type(dialog().getByLabelText('Terminal reference'), 'A1B2C3D4');
    await enter();
    await userEvent.click(await screen.findByRole('button', { name: 'Give up this sale' }));
    expect(dialog().getByText(/If the sale is not there, reverse the card transaction/)).toBeInTheDocument();
  });

  it('is not sent again after a day, when the server has forgotten the key', async () => {
    const pending = { key: 'k', body: { payments: [] }, total: 85.5, sentAt: new Date(Date.now() - 24 * 3_600_000).toISOString() };
    localStorage.setItem(CART, JSON.stringify({ ...newCart(), lines: [{ key: 'l', medicine: panadol, unit: 'Pack', quantity: 1, discount: null }], pending }));
    await openPos();
    expect(await screen.findByText(/It is too old to check here/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Check again and complete' })).not.toBeInTheDocument();
  });

  it('is told apart from a refusal', () => {
    const error = (status: number, code: string) => new ApiError(status, code, '');
    for (const e of [error(0, 'COMMON.NETWORK_ERROR'), error(502, 'COMMON.UNEXPECTED_RESPONSE'), error(500, 'COMMON.INTERNAL_ERROR'), new TypeError('body lost')]) expect(isRefusal(e, false)).toBe(false);
    expect(isRefusal(error(503, 'COMMON.LOCK_TIMEOUT'), false)).toBe(true);
    expect(isRefusal(error(409, 'SALES.CASH_SESSION_NOT_OPEN'), true)).toBe(true);
    // These come before the server looks for the key, so they say nothing about the first attempt.
    for (const e of [error(503, 'COMMON.LOCK_TIMEOUT'), error(401, 'IDENTITY.TOKEN_INVALID'), error(403, 'IDENTITY.PERMISSION_DENIED'), error(429, 'COMMON.RATE_LIMITED')]) expect(isRefusal(e, true)).toBe(false);
  });
});

describe('the receipt after a sale', () => {
  // US-06-16-AC1, US-06-17-AC3, TS-06-095
  it('is printed by itself when the branch wants it, and a failed print is the same print again', async () => {
    api.on('GET /branches/b1/settings', () => ({ body: { items: [{ key: 'AutoPrintReceipt', value: true }] } }));
    let online = false;
    api.on(`POST ${SALES}/s1/prints`, () => (online ? { status: 201, body: printed([...server.sales.values()][0].sale) } : { status: 503, body: { code: 'COMMON.LOCK_TIMEOUT' } }));
    await openPos();
    await readyToPay();
    await payCash();
    expect(await screen.findByText('The data is busy. Please try again in a moment.')).toBeInTheDocument();
    online = true;
    await userEvent.click(button('Print the receipt'));
    await waitFor(() => expect(print).toHaveBeenCalledOnce());
    const prints = api.sent(`POST ${SALES}/s1/prints`);
    expect(prints.map((r) => r.body)).toEqual([{}, {}]); // paper and language of the branch
    expect(prints[0].headers.get('Idempotency-Key')).toBe(prints[1].headers.get('Idempotency-Key'));
    await userEvent.click(button('Print the receipt')); // a copy is another print
    await waitFor(() => expect(print).toHaveBeenCalledTimes(2));
    expect(api.sent(`POST ${SALES}/s1/prints`)[2].headers.get('Idempotency-Key')).not.toBe(prints[1].headers.get('Idempotency-Key'));
  });
});
