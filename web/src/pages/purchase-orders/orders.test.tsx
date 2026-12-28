import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import { orderSchema, packCost, type Order, type OrderLine } from './orders';

stubApi();

const P = 'procurement.purchase-orders.';
const reader = [`${P}read`];
const keeper = [`${P}read`, `${P}create`, 'procurement.receipts.read', 'procurement.receipts.create', 'procurement.receipts.post', 'catalog.medicines.read', 'catalog.costs.read', 'procurement.suppliers.read'];
const manager = [...keeper, `${P}approve`, `${P}cancel`, 'procurement.supplier-ledger.read'];

const LIST = '/branches/b1/purchase-orders';
const ORDER = `${LIST}/o1`;
const PAGE = '/b/b1/procurement/purchase-orders';
const RECEIPTS = '/branches/b1/goods-receipts';

const supplier = { id: 's1', code: 'SUP-1', nameAr: 'المتحدة للصيادلة', nameEn: 'United Pharmacists', status: 'Active' as const };
const panadol = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol Extra', tradeNameAr: null, strengthText: null };
const line: OrderLine = {
  id: 'l1', medicine: panadol, packSize: 20, orderedPacks: 10, expectedBonusPacks: 1, expectedUnitCostPerPack: 120, lineAmount: 1200, receivedPaidPacks: 0, receivedBonusPacks: 0, outstandingPacks: 10,
};
const draft: Order = {
  id: 'o1', status: 'Draft', number: 'CAI01-PO-2026-000001', supplier, expectedDeliveryDate: null, notes: null, totalAmount: 1200, submittedAt: null, submittedBy: null, creditLimitAcknowledgedBy: null,
  approvalMode: null, approvedAt: null, approvedBy: null, rejectedAt: null, rejectedBy: null, rejectionReason: null, cancelledAt: null, cancelledBy: null, cancellationReason: null, closedAt: null, closedBy: null,
  closeReason: null, createdAt: '2026-12-20T08:00:00Z', createdBy: 'u2', editedBy: [], lines: [line],
};
const submitted: Order = { ...draft, status: 'Submitted', submittedAt: '2026-12-21T08:00:00Z', submittedBy: 'u2' };
const approved: Order = { ...submitted, status: 'Approved', approvalMode: 'Manual', approvedAt: '2026-12-22T08:00:00Z', approvedBy: 'u3' };
const partly: Order = { ...approved, status: 'PartiallyReceived', lines: [{ ...line, receivedPaidPacks: 4, receivedBonusPacks: 1, outstandingPacks: 6 }] };
const page = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, totalCount: items.length });

let server: { order: Order; etag: number };
type Body = { lines: Record<string, unknown>[] } & Record<string, unknown>;

beforeEach(() => {
  server = { order: draft, etag: 1 };
  const store = (body: Body) => {
    server.etag++;
    server.order = { ...draft, lines: body.lines.map((l, i) => ({ ...line, ...(l as object), id: `n${server.etag}-${i}`, medicine: { ...panadol, id: String(l.medicineId) } })) };
    return { body: server.order, etag: String(server.etag) };
  };
  api.on(`GET ${ORDER}`, () => ({ body: server.order, etag: String(server.etag) }));
  api.on(`POST ${LIST}`, ({ body }) => ({ status: 201, ...store(body as Body) }));
  api.on(`PUT ${ORDER}`, ({ body, headers }) => (headers.get('If-Match') === String(server.etag) ? store(body as Body) : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
  api.on(`POST ${ORDER}/submit`, () => ({ body: submitted, etag: '9' }));
  api.on(`GET ${RECEIPTS}`, () => ({ body: page([]) }));
  api.on('GET /suppliers', () => ({ body: page([supplier]) }));
  api.on('GET /catalog/medicines/m2', () => ({ body: { ...panadol, id: 'm2', packSize: 20, lastPurchaseCost: 4.4045 } }));
  api.on('GET /catalog/medicines/search', ({ url }) => {
    const all = [{ ...panadol, dosageForm: { en: 'Tablet', ar: 'قرص' } }, { ...panadol, id: 'm2', tradeNameEn: 'Panadol Cold', dosageForm: { en: 'Tablet', ar: 'قرص' } }];
    const q = url.searchParams.get('q')!;
    return { body: { items: q === '6221000000017' ? [all[0]] : q === '6221000000024' ? [all[1]] : [] } };
  });
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const scanner = () => screen.getByRole('combobox', { name: 'Scan a barcode or search a medicine' });
const lineOf = (name: RegExp) => within(screen.getByRole('group', { name }));
const scan = async (code: string) => {
  fireEvent.change(scanner(), { target: { value: code } });
  fireEvent.keyDown(scanner(), { key: 'Enter' });
  await act(async () => {});
};
const open = async (order: Order, permissions: string[], user = {}, language: 'ar' | 'en' = 'en') => {
  server.order = order;
  openAs(`${PAGE}/o1`, { permissions, ...user }, language);
  return screen.findByRole('heading', { name: draft.number });
};

describe('values of an order', () => {
  // US-05-09-AC2
  it('are checked before sending, and the last cost of a pack is exact', () => {
    const values = { supplier: { id: 's', label: 'S' }, expectedDeliveryDate: '', notes: '', lines: [{ key: 'k', medicineId: 'm', medicineName: 'M', orderedPacks: '٠', expectedBonusPacks: '', expectedUnitCostPerPack: '' }] };
    expect(orderSchema.safeParse(values).error!.issues.map((i) => [i.path.join('.'), i.message])).toEqual([['lines.0.orderedPacks', 'PROCUREMENT.INVALID_QUANTITY'], ['lines.0.expectedUnitCostPerPack', 'PROCUREMENT.INVALID_UNIT_COST']]);
    expect(packCost(4.4045, 20)).toBe('88.09');
    expect(packCost(0.0001, 3)).toBe('0.0003');
  });
});

describe('draft order', () => {
  // US-05-09-AC1, FR-05-026
  it('is filled in with a scanner and Enter alone, starting with the last purchase cost', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper });
    const supplierInput = await screen.findByRole('combobox', { name: 'Supplier' });
    await waitFor(() => expect(supplierInput).toHaveFocus());
    await userEvent.click(supplierInput);
    await userEvent.click(await screen.findByRole('option', { name: 'United Pharmacists' }));

    await scan('6221000000024');
    await waitFor(() => expect(lineOf(/^Line 1: Panadol Cold/).getByLabelText('Packs')).toHaveFocus());
    await waitFor(() => expect(lineOf(/^Line 1/).getByLabelText('Cost per pack')).toHaveValue('88.09'));
    await userEvent.keyboard('10{Enter}1{Enter}{Enter}');
    expect(scanner()).toHaveFocus();
    await scan('6221000000024');
    await waitFor(() => expect(lineOf(/^Line 1/).getByLabelText('Packs')).toHaveFocus());
    expect(screen.queryByRole('group', { name: /^Line 2/ })).not.toBeInTheDocument();
    expect(api.sent(`POST ${LIST}`)).toHaveLength(0); // Enter never sent the form

    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    const [sent] = api.sent(`POST ${LIST}`);
    expect(sent.headers.get('Idempotency-Key')).toBeTruthy();
    expect(sent.body).toEqual({ supplierId: 's1', expectedDeliveryDate: null, notes: '', lines: [{ medicineId: 'm2', orderedPacks: 10, expectedBonusPacks: 1, expectedUnitCostPerPack: '88.09' }] });
    expect(window.location.pathname).toBe(`${PAGE}/o1`);
    expect(lineOf(/^Line 1/).getByText('EGP 1,200.00')).toBeInTheDocument();
  });

  // CS-11
  it('is created once when the answer was lost', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper });
    await userEvent.click(await screen.findByRole('combobox', { name: 'Supplier' }));
    await userEvent.click(await screen.findByRole('option', { name: 'United Pharmacists' }));
    const works = api.handlers[`POST ${LIST}`];
    api.on(`POST ${LIST}`, () => ({ status: 503, body: { code: 'COMMON.LOCK_TIMEOUT' } }));
    await userEvent.click(button('Save the draft'));
    await screen.findByText(/busy/i);
    api.on(`POST ${LIST}`, works);
    await userEvent.click(button('Save the draft'));
    await screen.findByText(/The draft is saved/);
    const [first, second] = api.sent(`POST ${LIST}`);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
  });

  it('asks for no cost that the user may not see', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper.filter((p) => p !== 'catalog.costs.read') });
    await screen.findByRole('combobox', { name: 'Supplier' });
    await scan('6221000000024');
    await screen.findByRole('group', { name: /^Line 1/ });
    expect(api.sent('GET /catalog/medicines/m2')).toHaveLength(0);
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText('Check these lines: 1')).toBeInTheDocument();
    expect(lineOf(/^Line 1/).getByLabelText('Packs')).toHaveAccessibleDescription(/more than zero/);
    expect(lineOf(/^Line 1/).getByLabelText('Cost per pack')).toHaveAccessibleDescription('Enter a valid cost per pack.');
  });

  it('keeps what was typed when somebody else saved it, and asks before it is left', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([]) }));
    await open(draft, keeper);
    await userEvent.type(screen.getByLabelText('Notes'), 'call first');
    server.etag = 5;
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText(/What you typed is still here/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Stay on this page' }));
    await userEvent.click(button('Save what I typed'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect((api.sent(`PUT ${ORDER}`).at(-1)!.body as Body).notes).toBe('call first');
  });
});

describe('submitting', () => {
  // US-05-10-AC1
  it('shows the credit limit to a manager and sends the order after a second confirmation', async () => {
    await open(draft, manager);
    api.on(`POST ${ORDER}/submit`, ({ body }) =>
      (body as { acknowledgeCreditLimit: boolean }).acknowledgeCreditLimit
        ? { body: submitted, etag: '9' }
        : { status: 422, body: { code: 'PROCUREMENT.CREDIT_LIMIT_ACKNOWLEDGEMENT_REQUIRED', credit: { balance: 400, openOrders: 500, order: 1200, projected: 2100, limit: 2000 } } });
    await userEvent.click(button('Submit'));
    expect(await screen.findByText('Supplier: United Pharmacists. Lines: 1. Expected total: EGP 1,200.00')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Submit the order' }));
    for (const amount of ['EGP 400.00', 'EGP 500.00', 'EGP 2,100.00', 'EGP 2,000.00']) expect(await dialog().findByText(amount)).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Submit although the limit is exceeded' }));
    expect(await screen.findByText(/The people who may approve it were notified/)).toBeInTheDocument();
    expect(api.sent(`POST ${ORDER}/submit`).at(-1)!.headers.get('If-Match')).toBe('1');
    expect(api.sent(`PUT ${ORDER}`)).toHaveLength(0); // nothing had changed
  });

  // FR-05-030
  it('tells a storekeeper only that the limit is exceeded, in Arabic too', async () => {
    await open(draft, keeper, {}, 'ar');
    api.on(`POST ${ORDER}/submit`, () => ({ status: 422, body: { code: 'PROCUREMENT.CREDIT_LIMIT_ACKNOWLEDGEMENT_REQUIRED' } }));
    await userEvent.click(button('إرسال'));
    await userEvent.click(await screen.findByRole('button', { name: 'إرسال الأمر' }));
    expect(await dialog().findByText(/حده الائتماني/)).toBeInTheDocument();
    expect(dialog().queryByText('الحد الائتماني')).not.toBeInTheDocument();
    expect(button('إرسال رغم تجاوز الحد')).toBeInTheDocument();
  });

  // US-05-10-AC2
  it('closes the dialog and says why when the limit blocks the order', async () => {
    await open(draft, keeper);
    api.on(`POST ${ORDER}/submit`, () => ({ status: 422, body: { code: 'PROCUREMENT.CREDIT_LIMIT_EXCEEDED' } }));
    await userEvent.click(button('Submit'));
    await userEvent.click(await screen.findByRole('button', { name: 'Submit the order' }));
    expect(await screen.findByText(/the settings do not allow that/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('says that an order below the threshold is approved at once, and why a draft was sent back', async () => {
    await open({ ...draft, rejectedAt: '2026-12-21T09:00:00Z', rejectedBy: 'u3', rejectionReason: 'Too many packs' }, keeper);
    expect(screen.getByText('Too many packs')).toBeInTheDocument();
    api.on(`POST ${ORDER}/submit`, () => ({ body: { ...approved, approvalMode: 'BelowThreshold', approvedBy: null }, etag: '9' }));
    await userEvent.click(button('Submit'));
    await userEvent.click(await screen.findByRole('button', { name: 'Submit the order' }));
    expect(await screen.findByText(/Submitted and approved/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Receive the goods' })).toHaveAttribute('href', '/b/b1/procurement/receipts/new?order=o1');
  });
});

describe('deciding about an order', () => {
  // US-05-10-AC1, FR-05-029
  it('approves it, or sends it back with a reason', async () => {
    await open({ ...submitted, creditLimitAcknowledgedBy: 'u2' }, manager);
    expect(screen.getByText(/exceeds the credit limit of the supplier/)).toBeInTheDocument();
    await userEvent.click(button('Send back'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'short');
    await userEvent.click(dialog().getByRole('button', { name: 'Send the order back' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    expect(api.sent(`POST ${ORDER}/reject`)).toHaveLength(0);
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel' }));

    api.on(`POST ${ORDER}/approve`, () => ({ body: approved, etag: '2' }));
    await userEvent.click(button('Approve'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve the order' }));
    expect(await screen.findByText(/The order is approved/)).toBeInTheDocument();
    expect(api.sent(`POST ${ORDER}/approve`)[0].headers.get('If-Match')).toBe('1');
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  // US-05-10-AC2
  it('is not offered to those who wrote, changed or submitted it', async () => {
    await open({ ...submitted, editedBy: ['u1'] }, manager);
    expect(screen.getByText(/another person has to approve it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  it('offers the newest version when somebody else decided first', async () => {
    await open(submitted, manager);
    api.on(`POST ${ORDER}/approve`, () => ({ status: 409, body: { code: 'PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION' } }));
    await userEvent.click(button('Approve'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve the order' }));
    server.order = approved;
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    expect(await screen.findByRole('link', { name: 'Receive the goods' })).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  // US-05-11-AC1, US-05-11-AC2
  it('cancels an order without receipts and closes one with missing packs, each with a reason', async () => {
    await open(partly, manager);
    expect(screen.queryByRole('button', { name: 'Cancel the order' })).not.toBeInTheDocument();
    api.on(`POST ${ORDER}/close`, () => ({ body: { ...partly, status: 'Closed', closedAt: '2026-12-24T09:00:00Z', closedBy: 'u1', closeReason: 'The rest is out of stock' }, etag: '3' }));
    await userEvent.click(button('Close the order'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'The rest is out of stock');
    await userEvent.click(dialog().getByRole('button', { name: 'Close this order for good' }));
    expect(await screen.findByText('The order is closed.')).toBeInTheDocument();
    expect(api.sent(`POST ${ORDER}/close`)[0].body).toEqual({ reason: 'The rest is out of stock' });
    expect(screen.queryByRole('link', { name: 'Receive the goods' })).not.toBeInTheDocument();
  });

  it('closes a complete order without a reason', async () => {
    await open({ ...partly, status: 'Received' }, manager);
    api.on(`POST ${ORDER}/close`, () => ({ body: { ...partly, status: 'Closed', closedAt: '2026-12-24T09:00:00Z' }, etag: '3' }));
    await userEvent.click(button('Close the order'));
    expect(dialog().queryByRole('textbox')).not.toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Close this order for good' }));
    expect(await screen.findByText('The order is closed.')).toBeInTheDocument();
  });

  // US-05-12-AC1
  it('shows what came and what is missing, with the receipts, and prints on A4', async () => {
    const print = vi.fn();
    vi.stubGlobal('print', print);
    api.on(`GET ${RECEIPTS}`, () => ({ body: page([{ id: 'r1', status: 'Posted', number: 'CAI01-RCV-2026-000001', supplier, supplierDeliveryNoteNumber: null, supplierDeliveryDate: '2026-12-23', businessDate: '2026-12-23', totalNetAmount: 480, lineCount: 1 }]) }));
    await open(partly, [...reader, 'procurement.receipts.read']);
    const row = within(screen.getByRole('table', { name: 'Lines' })).getAllByRole('row')[1];
    for (const text of ['10', 'EGP 120.00', 'EGP 1,200.00', '4 + bonus 1', '6']) expect(row).toHaveTextContent(text);
    expect(await screen.findByRole('link', { name: 'CAI01-RCV-2026-000001' })).toHaveAttribute('href', '/b/b1/procurement/receipts/r1');
    expect(api.sent(`GET ${RECEIPTS}`)[0].url.searchParams.get('purchaseOrderId')).toBe('o1');
    for (const name of [/Close/, /Approve/, /Cancel/]) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
    await userEvent.click(button('Print A4'));
    expect(print).toHaveBeenCalled();
    window.dispatchEvent(new Event('afterprint'));
  });
});

describe('receiving an order', () => {
  const receivable = { id: 'o1', number: draft.number, status: 'PartiallyReceived', supplier, lines: [{ ...partly.lines[0], expectedBonusPacks: 2 }, { ...line, id: 'l2', medicine: { ...panadol, id: 'm9', tradeNameEn: 'Complete' }, outstandingPacks: 0 }] };
  const receiptPage = '/b/b1/procurement/receipts';

  // US-05-12-AC1, FR-05-033
  it('starts with the packs that are still to come and shows the price difference', async () => {
    api.on(`GET ${ORDER}/receivable-lines`, () => ({ body: receivable }));
    const orderLine = { id: 'l1', orderedPacks: 10, receivedPacks: 4, outstandingPacks: 6, expectedUnitCostPerPack: 120, priceDifference: 5, priceDifferencePercent: 4.17 };
    const receipt = {
      id: 'r1', status: 'Draft', number: null, purchaseOrder: { id: 'o1', number: draft.number }, supplier, supplierDeliveryNoteNumber: 'DN-1', supplierInvoiceReference: null, supplierDeliveryDate: '2026-12-23', notes: null, totalNetAmount: 750,
      postedAt: null, postedBy: null, reversedAt: null, reversedBy: null, reversalReason: null, createdAt: '2026-12-23T08:00:00Z',
      lines: [{ id: 'x1', medicine: panadol, packSize: 20, batchNumber: 'B1', expiryDate: '2029-11-30', manufactureDate: null, paidPacks: 6, bonusPacks: 1, unitCostPerPack: 125, discountPercent: 0, netAmount: 750, receivedBaseUnits: 140, effectiveUnitCost: 5.3571, remainingShelfLifeDays: null, shelfLifeOverrideReason: null, shelfLifeOverrideBy: null, orderLine }],
    };
    api.on(`POST ${RECEIPTS}`, () => ({ status: 201, body: receipt, etag: '1' }));
    openAs(`${receiptPage}/new?order=o1`, { permissions: keeper });
    const group = within(await screen.findByRole('group', { name: /^Line 1: Panadol Extra/ }));
    expect(screen.queryByRole('group', { name: /^Line 2/ })).not.toBeInTheDocument();
    expect(group.getByLabelText('Packs')).toHaveValue('6');
    expect(group.getByLabelText('Bonus')).toHaveValue('1');
    expect(group.getByLabelText('Cost per pack')).toHaveValue('120');
    expect(group.getByText('To come: 6 of 10, at EGP 120.00')).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Supplier' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: draft.number })).toHaveAttribute('href', `${PAGE}/o1`);
    await userEvent.type(group.getByLabelText('Batch'), 'B1');
    await userEvent.type(group.getByLabelText('Expiry'), '11/2029');
    await userEvent.clear(group.getByLabelText('Cost per pack'));
    await userEvent.type(group.getByLabelText('Cost per pack'), '125');
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText('Dearer than ordered: EGP 5.00 (4.17%)')).toBeInTheDocument();
    expect(api.sent(`POST ${RECEIPTS}`)[0].body).toMatchObject({ purchaseOrderId: 'o1', supplierId: 's1', lines: [{ medicineId: 'm1', paidPacks: 6, bonusPacks: 1, unitCostPerPack: '125' }] });
    expect(window.location.pathname).toBe(`${receiptPage}/r1`);

    // US-05-12-AC2
    api.on(`POST ${RECEIPTS}/r1/validate`, () => ({ status: 422, body: { code: 'PROCUREMENT.OVER_RECEIPT_TOLERANCE_EXCEEDED', errors: { 'lines[0].paidPacks': ['PROCUREMENT.OVER_RECEIPT_TOLERANCE_EXCEEDED'] } } }));
    await userEvent.click(button('Post'));
    await waitFor(() => expect(lineOf(/^Line 1/).getByLabelText('Packs')).toHaveAccessibleDescription('These are more packs than the order allows.'));
  });

  it('says why an order cannot be received', async () => {
    api.on(`GET ${ORDER}/receivable-lines`, () => ({ status: 409, body: { code: 'PROCUREMENT.PURCHASE_ORDER_NOT_RECEIVABLE' } }));
    openAs(`${receiptPage}/new?order=o1`, { permissions: keeper });
    expect(await screen.findByText(/an approved purchase order that is still open/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save the draft' })).not.toBeInTheDocument();
  });
});

describe('list', () => {
  it('filters the orders in the address and offers no new one to a reader', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([{ ...partly, lineCount: 1 }]) }));
    openAs(PAGE, { permissions: reader });
    expect(await screen.findByRole('link', { name: draft.number })).toHaveAttribute('href', `${PAGE}/o1`);
    expect(screen.queryByRole('link', { name: 'New purchase order' })).not.toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Partly received');
    await waitFor(() => expect(Object.fromEntries(api.sent(`GET ${LIST}`).at(-1)!.url.searchParams)).toEqual({ status: 'PartiallyReceived' }));
  });

  // US-05-09-AC3
  it('is not open to a cashier', async () => {
    openAs(PAGE, { permissions: ['sales.pos.sell'] });
    expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
    expect(api.sent(`GET ${LIST}`)).toHaveLength(0);
  });
});
