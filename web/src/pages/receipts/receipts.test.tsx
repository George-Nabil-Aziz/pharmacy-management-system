import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { dayIn } from '../../lib/format';
import { api, openAs, stubApi } from '../../test/app';
import { readExpiry, showExpiry, type Receipt, type ReceiptLine } from './receipts';

stubApi();

const R = 'procurement.receipts.';
const reader = [`${R}read`];
const keeper = [`${R}read`, `${R}create`, `${R}post`, 'catalog.medicines.read', 'procurement.suppliers.read'];
const manager = [...keeper, `${R}reverse`, `${R}override-shelf-life`];

const LIST = '/branches/b1/goods-receipts';
const RECEIPT = `${LIST}/r1`;
const PAGE = '/b/b1/procurement/receipts';

const supplier = { id: 's1', code: 'SUP-1', nameAr: 'المتحدة للصيادلة', nameEn: 'United Pharmacists', status: 'Active' as const };
const panadol = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol Extra', tradeNameAr: null, strengthText: null };
const line: ReceiptLine = {
  id: 'l1', medicine: panadol, packSize: 20, batchNumber: 'ab123', expiryDate: '2028-11-30', manufactureDate: null, paidPacks: 10, bonusPacks: 1, unitCostPerPack: 102, discountPercent: 5,
  netAmount: 969, receivedBaseUnits: 220, effectiveUnitCost: 4.4045, remainingShelfLifeDays: null, shelfLifeOverrideReason: null, shelfLifeOverrideBy: null, invoicedPaidPacks: 0,
};
const draft: Receipt = {
  id: 'r1', status: 'Draft', number: null, supplier, supplierDeliveryNoteNumber: 'DN-5531', supplierInvoiceReference: null, supplierDeliveryDate: '2026-12-20', notes: null, totalNetAmount: 969,
  postedAt: null, postedBy: null, reversedAt: null, reversedBy: null, reversalReason: null, createdAt: '2026-12-20T08:00:00Z', invoicingStatus: null, lines: [line],
};
const posted: Receipt = { ...draft, status: 'Posted', number: 'CAI01-RCV-2026-000001', postedAt: '2026-12-24T08:00:00Z', postedBy: 'u1', invoicingStatus: 'NotInvoiced', lines: [{ ...line, remainingShelfLifeDays: 706 }] };
const page = <T,>(items: T[], totalCount = items.length) => ({ items, page: 1, pageSize: 25, totalCount });

/** The draft on the server and its ETag; saving it here stores what was sent. */
let server: { receipt: Receipt; etag: number };
type Body = { lines: Record<string, unknown>[] } & Record<string, unknown>;

beforeEach(() => {
  server = { receipt: draft, etag: 1 };
  const store = (body: Body) => {
    server.etag++;
    server.receipt = { ...draft, lines: body.lines.map((l, i) => ({ ...line, id: `n${server.etag}-${i}`, ...(l as object), medicine: { ...panadol, id: String(l.medicineId) } })) };
    return { body: server.receipt, etag: String(server.etag) };
  };
  api.on(`GET ${RECEIPT}`, () => ({ body: server.receipt, etag: String(server.etag) }));
  api.on(`POST ${LIST}`, ({ body }) => ({ status: 201, ...store(body as Body) }));
  api.on(`PUT ${RECEIPT}`, ({ body, headers }) => (headers.get('If-Match') === String(server.etag) ? store(body as Body) : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
  api.on(`POST ${RECEIPT}/validate`, () => ({ body: { shelfLifeWarnings: [] } }));
  api.on(`POST ${RECEIPT}/post`, () => ({ body: posted, etag: '9' }));
  api.on('GET /suppliers', () => ({ body: page([supplier]) }));
  api.on('GET /suppliers/s1', () => ({ body: supplier }));
  api.on('GET /catalog/medicines/m1', () => ({ body: panadol }));
  api.on('GET /catalog/medicines/search', ({ url }) => {
    const all = [{ ...panadol, dosageForm: { en: 'Tablet', ar: 'قرص' } }, { ...panadol, id: 'm2', tradeNameEn: 'Panadol Cold', dosageForm: { en: 'Tablet', ar: 'قرص' } }];
    const q = url.searchParams.get('q')!;
    return { body: { items: q === '6221000000017' ? [all[0]] : q === '6221000000024' ? [all[1]] : q.startsWith('pana') ? all : [] } };
  });
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const scanner = () => screen.getByRole('combobox', { name: 'Scan a barcode or search a medicine' });
const lineOf = (name: RegExp) => within(screen.getByRole('group', { name }));
/** A scanner types a code in a few milliseconds and presses Enter, long before a list could appear. */
const scan = async (code: string) => {
  fireEvent.change(scanner(), { target: { value: code } });
  fireEvent.keyDown(scanner(), { key: 'Enter' });
  await act(async () => {});
};
const openDraft = async (permissions = keeper, language: 'ar' | 'en' = 'en') => {
  const app = openAs(`${PAGE}/r1`, { permissions }, language);
  await screen.findByRole('group', { name: /Panadol Extra/ });
  return app;
};
const lastBody = (name: string) => api.sent(name).at(-1)!.body as Body;

describe('expiry dates as they are typed', () => {
  // US-05-04-AC1
  it('reads month and year, also without a separator, and whole dates', () => {
    for (const typed of ['11/2028', '11/28', '1128', '112028', '١١/٢٠٢٨', '11-2028']) expect(readExpiry(typed), typed).toBe('11/2028');
    expect(readExpiry('128')).toBe('01/2028');
    expect(readExpiry('30/11/2028')).toBe('2028-11-30');
    expect(readExpiry('2028-11-30')).toBe('2028-11-30');
    for (const typed of ['', '13/2028', '00/28', '31/02/2028', 'x']) expect(readExpiry(typed), typed).toBeNull();
    expect(showExpiry('2028-02-29')).toBe('02/2028');
    expect(showExpiry('2028-02-28')).toBe('28/02/2028');
    expect(showExpiry('11/2028')).toBe('11/2028');
  });
});

describe('draft editor', () => {
  // US-05-04-AC1, US-05-04-AC2
  it('is filled in with a scanner and Enter alone, and shows the amounts of the server', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper });
    const supplierInput = await screen.findByRole('combobox', { name: 'Supplier' });
    await waitFor(() => expect(supplierInput).toHaveFocus());
    await userEvent.type(supplierInput, 'united');
    // The list of the empty field goes away when the search for the typed text starts.
    await waitFor(() => expect(api.requests.some((r) => r.name === 'GET /suppliers' && JSON.stringify(r).includes('united'))).toBe(true));
    await userEvent.click(await screen.findByRole('option', { name: 'United Pharmacists' }));
    await waitFor(() => expect(supplierInput).toHaveValue('United Pharmacists'));
    await userEvent.keyboard('{Enter}DN-5531{Enter}{Enter}');
    expect(screen.getByLabelText("Supplier's delivery note")).toHaveValue('DN-5531');
    expect(screen.getByLabelText('Delivery date')).toHaveFocus();
    await userEvent.keyboard('{Enter}');
    expect(scanner()).toHaveFocus();

    await scan('6221000000017');
    await waitFor(() => expect(lineOf(/^Line 1: Panadol Extra/).getByLabelText('Batch')).toHaveFocus());
    await userEvent.keyboard('ab123{Enter}1128{Enter}10{Enter}1{Enter}102.00{Enter}');
    expect(scanner()).toHaveFocus();
    expect(lineOf(/^Line 1/).getByLabelText('Expiry')).toHaveValue('11/2028');
    await scan('6221000000024');
    await waitFor(() => expect(lineOf(/^Line 2: Panadol Cold/).getByLabelText('Batch')).toHaveFocus());
    await userEvent.keyboard('C7{Enter}3/2029{Enter}5{Enter}{Enter}٥٠٫٥{Enter}');
    expect(screen.getAllByText('After saving')).toHaveLength(2);
    expect(api.sent(`POST ${LIST}`)).toHaveLength(0); // Enter never sent the form

    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect(lastBody(`POST ${LIST}`)).toEqual({
      supplierId: 's1', supplierDeliveryNoteNumber: 'DN-5531', supplierInvoiceReference: '', supplierDeliveryDate: dayIn('Africa/Cairo'), notes: '',
      lines: [
        { medicineId: 'm1', batchNumber: 'ab123', expiryDate: '11/2028', manufactureDate: null, paidPacks: 10, bonusPacks: 1, unitCostPerPack: '102.00', discountPercent: '0', shelfLifeOverrideReason: '' },
        { medicineId: 'm2', batchNumber: 'C7', expiryDate: '03/2029', manufactureDate: null, paidPacks: 5, bonusPacks: 0, unitCostPerPack: '50.5', discountPercent: '0', shelfLifeOverrideReason: '' },
      ],
    });
    expect(window.location.pathname).toBe(`${PAGE}/r1`);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(lineOf(/^Line 1/).getByText('EGP 969.00')).toBeInTheDocument();
    expect(lineOf(/^Line 1/).getByText('Units: 220')).toBeInTheDocument();

    await userEvent.type(lineOf(/^Line 1/).getByLabelText('Packs'), '0');
    expect(lineOf(/^Line 1/).getByText('After saving')).toBeInTheDocument();
    expect(lineOf(/^Line 2/).queryByText('After saving')).not.toBeInTheDocument();
    fireEvent.keyDown(lineOf(/^Line 1/).getByLabelText('Packs'), { key: 's', code: 'KeyS', ctrlKey: true });
    await waitFor(() => expect(lastBody(`PUT ${RECEIPT}`).lines[0].paidPacks).toBe(100));
    expect(api.sent(`GET ${RECEIPT}`)).toHaveLength(0);
  });

  it('goes to the waiting line when a medicine is scanned twice, and says when a barcode is unknown', async () => {
    await openDraft();
    await waitFor(() => expect(scanner()).toHaveFocus());
    await scan('6221000000024');
    await screen.findByRole('group', { name: /^Line 2/ });
    await scan('6221000000024');
    expect(lineOf(/^Line 2/).getByLabelText('Batch')).toHaveFocus();
    expect(screen.queryByRole('group', { name: /^Line 3/ })).not.toBeInTheDocument();
    await scan('9999999999999');
    expect(await screen.findByText('Nothing found.')).toBeInTheDocument();
    expect(scanner()).toHaveValue('9999999999999');
  });

  // US-05-04-AC4
  it('shows wrong entries in their line before sending', async () => {
    await openDraft();
    const first = lineOf(/^Line 1/);
    await userEvent.clear(first.getByLabelText('Packs'));
    await userEvent.clear(first.getByLabelText('Bonus'));
    await userEvent.type(first.getByLabelText('Discount %'), '{Backspace}120');
    await userEvent.clear(first.getByLabelText('Expiry'));
    await userEvent.type(first.getByLabelText('Expiry'), '13/2028');
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText('Check these lines: 1')).toBeInTheDocument();
    expect(first.getByLabelText('Packs')).toHaveAccessibleDescription(/more than zero/);
    expect(first.getByLabelText('Discount %')).toHaveAccessibleDescription(/more than the whole amount/);
    expect(first.getByLabelText('Expiry')).toHaveAccessibleDescription(/for example 11\/2028/);
    await userEvent.type(first.getByLabelText('Packs'), '5');
    await userEvent.clear(first.getByLabelText('Cost per pack'));
    await waitFor(() => expect(first.getByLabelText('Cost per pack')).toHaveAccessibleDescription('Enter a valid cost per pack.'));
    expect(api.sent(`PUT ${RECEIPT}`)).toHaveLength(0);
  });

  // US-05-05-AC1, US-05-05-AC5
  it('puts the refusals of the server in the right line', async () => {
    server.receipt = { ...draft, lines: [line, { ...line, id: 'l2', medicine: { ...panadol, id: 'm2', tradeNameEn: 'Panadol Cold' } }] };
    await openDraft();
    api.on(`POST ${RECEIPT}/validate`, () => ({ status: 422, body: { code: 'PROCUREMENT.BATCH_EXPIRED', errors: { 'lines[1].expiryDate': ['PROCUREMENT.BATCH_EXPIRED'] } } }));
    await userEvent.click(button('Post'));
    await waitFor(() => expect(lineOf(/^Line 2/).getByLabelText('Expiry')).toHaveAccessibleDescription('Expired stock cannot be received.'));
    expect(lineOf(/^Line 1/).getByLabelText('Expiry')).not.toHaveAccessibleDescription();
    expect(screen.getByText('Check these lines: 2')).toBeInTheDocument();
    expect(api.sent(`PUT ${RECEIPT}`)).toHaveLength(0); // nothing had changed

    api.on(`POST ${RECEIPT}/validate`, () => ({ body: { shelfLifeWarnings: [] } }));
    api.on(`POST ${RECEIPT}/post`, () => ({ status: 422, body: { code: 'INVENTORY.BATCH_EXPIRY_MISMATCH', medicineId: 'm1', batchNumber: 'AB123', existingExpiryDate: '2028-12-31' } }));
    await userEvent.click(button('Post'));
    await userEvent.click(await screen.findByRole('button', { name: 'Add to stock' }));
    expect(await screen.findByText('12/2028')).toBeInTheDocument();
    expect(lineOf(/^Line 1/).getByLabelText('Expiry')).toHaveAccessibleDescription(/another expiry date/);
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  // US-05-04-AC3
  it('keeps what was typed when somebody else saved the draft, and saves it on request', async () => {
    await openDraft();
    await userEvent.type(screen.getByLabelText('Notes'), 'two boxes');
    server.etag = 5;
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText(/What you typed is still here/)).toBeInTheDocument();
    expect(screen.getByLabelText('Notes')).toHaveValue('two boxes');
    await userEvent.click(button('Save what I typed'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect(lastBody(`PUT ${RECEIPT}`).notes).toBe('two boxes');
    expect(api.sent(`PUT ${RECEIPT}`).at(-1)!.headers.get('If-Match')).toBe('5');
  });

  it('opens the version of the other user when asked to', async () => {
    await openDraft();
    await userEvent.type(screen.getByLabelText('Notes'), 'mine');
    server = { receipt: { ...draft, notes: 'theirs' }, etag: 5 };
    await userEvent.click(button('Save the draft'));
    await userEvent.click(await screen.findByRole('button', { name: 'Open their version and drop mine' }));
    await waitFor(() => expect(screen.getByLabelText('Notes')).toHaveValue('theirs'));
  });

  it('gives no amounts to a line that was changed while it was being saved', async () => {
    await openDraft();
    let answer = () => {};
    const waiting = new Promise<void>((resolve) => (answer = resolve));
    const real = globalThis.fetch;
    vi.stubGlobal('fetch', async (path: string, init?: RequestInit) => {
      if (init?.method === 'PUT') await waiting;
      return real(path, init);
    });
    await userEvent.type(screen.getByLabelText('Notes'), 'x');
    await userEvent.click(button('Save the draft'));
    await userEvent.type(lineOf(/^Line 1/).getByLabelText('Packs'), '0');
    await act(async () => answer());
    await waitFor(() => expect(screen.getByText(/Total when last saved/)).toBeInTheDocument());
    expect(lineOf(/^Line 1/).getByText('After saving')).toBeInTheDocument();
    expect(lineOf(/^Line 1/).getByLabelText('Packs')).toHaveValue('100');
  });

  it('asks before unsaved work is left', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([]) }));
    await openDraft();
    await userEvent.click(button('Remove Panadol Extra'));
    expect(screen.getByText(/^No lines yet/)).toBeInTheDocument();
    expect(scanner()).toHaveFocus();
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Stay on this page' }));
    expect(window.location.pathname).toBe(`${PAGE}/r1`);
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Leave without saving' }));
    expect(await screen.findByText('No matching goods receipts.')).toBeInTheDocument();
  });

  // US-05-04-AC3
  it('deletes a draft', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([]) }));
    api.on(`DELETE ${RECEIPT}`, () => ({ status: 204 }));
    await openDraft();
    await userEvent.click(button('Delete the draft'));
    await userEvent.click(dialog().getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('The draft was deleted.')).toBeInTheDocument();
    expect(api.sent(`DELETE ${RECEIPT}`)).toHaveLength(1);
  });

  // US-05-04-AC5
  it('explains why it cannot be posted, and saves again after a pack size changed', async () => {
    await openDraft();
    api.on(`POST ${RECEIPT}/validate`, () => ({ status: 422, body: { code: 'PROCUREMENT.PURCHASE_ORDER_REQUIRED' } }));
    await userEvent.click(button('Post'));
    expect(await screen.findByText(/without a purchase order is turned off/)).toBeInTheDocument();
    api.on(`POST ${RECEIPT}/validate`, () => ({ status: 409, body: { code: 'INVENTORY.PACK_SIZE_CHANGED', errors: { 'lines[0].medicineId': ['INVENTORY.PACK_SIZE_CHANGED'] } } }));
    await userEvent.click(button('Post'));
    expect(await lineOf(/^Line 1/).findByText(/pack size of a medicine changed/)).toBeInTheDocument();
    expect(api.sent(`PUT ${RECEIPT}`)).toHaveLength(0);
    api.on(`POST ${RECEIPT}/validate`, () => ({ body: { shelfLifeWarnings: [] } }));
    await userEvent.click(button('Post'));
    await screen.findByRole('dialog');
    expect(api.sent(`PUT ${RECEIPT}`)).toHaveLength(1);
  });
});

describe('posting', () => {
  const short = { shelfLifeWarnings: [{ line: 0, lineId: 'l1', remainingDays: 142, minimumDays: 180, hasReason: false }] };

  // US-05-06-AC1, US-05-06-AC4
  it('posts once with the version the user saw, and repeats a lost answer with the same key', async () => {
    await openDraft();
    let lost = true;
    api.on(`POST ${RECEIPT}/post`, () => (lost ? { status: 503, body: { code: 'COMMON.LOCK_TIMEOUT' } } : { body: posted, etag: '9' }));
    await userEvent.click(button('Post'));
    expect(await screen.findByText('Supplier: United Pharmacists. Lines: 1. Total: EGP 969.00')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Add to stock' }));
    await screen.findByText(/busy/i);
    lost = false;
    await userEvent.click(button('Post'));
    await userEvent.click(await screen.findByRole('button', { name: 'Add to stock' }));
    expect(await screen.findByRole('heading', { name: posted.number! })).toBeInTheDocument();
    expect(screen.getByText(/Posted. The quantities were added to stock/)).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${RECEIPT}/post`);
    expect(first.headers.get('If-Match')).toBe('1');
    expect(first.headers.get('Idempotency-Key')).toBeTruthy();
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
    expect(screen.queryByRole('button', { name: 'Save the draft' })).not.toBeInTheDocument();
  });

  // US-05-05-AC2, US-05-05-AC3
  it('asks a manager for the reason of every short-dated line and saves it with the draft', async () => {
    await openDraft(manager);
    api.on(`POST ${RECEIPT}/validate`, () => ({ body: short }));
    await userEvent.click(button('Post'));
    expect(await screen.findByText('Days left: 142. Minimum: 180.')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Add to stock' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    expect(api.sent(`PUT ${RECEIPT}`)).toHaveLength(0);
    await userEvent.type(dialog().getByLabelText('Reason for Panadol Extra'), 'Supplier takes back unsold units');
    await userEvent.click(dialog().getByRole('button', { name: 'Add to stock' }));
    await screen.findByRole('heading', { name: posted.number! });
    expect(lastBody(`PUT ${RECEIPT}`).lines[0].shelfLifeOverrideReason).toBe('Supplier takes back unsold units');
    expect(api.sent(`POST ${RECEIPT}/post`)[0].headers.get('If-Match')).toBe('2');
  });

  // US-05-05-AC4
  it('explains to a user without the permission that the manager has to post it', async () => {
    await openDraft(keeper, 'ar');
    api.on(`POST ${RECEIPT}/validate`, () => ({ body: short }));
    await userEvent.click(button('ترحيل'));
    expect(await screen.findByText(/اطلب من المدير ترحيلها/)).toBeInTheDocument();
    expect(dialog().queryByRole('textbox')).not.toBeInTheDocument();
    expect(api.sent(`POST ${RECEIPT}/post`)).toHaveLength(0);
  });

  it('offers no posting to someone who only creates drafts', async () => {
    await openDraft([`${R}read`, `${R}create`]);
    expect(screen.queryByRole('button', { name: 'Post' })).not.toBeInTheDocument();
    expect(button('Save the draft')).toBeInTheDocument();
  });

  // US-05-06-AC5
  it('opens the posted receipt when somebody else was faster', async () => {
    await openDraft();
    api.on(`POST ${RECEIPT}/post`, () => ({ status: 409, body: { code: 'PROCUREMENT.RECEIPT_NOT_DRAFT' } }));
    await userEvent.click(button('Post'));
    await userEvent.click(await screen.findByRole('button', { name: 'Add to stock' }));
    server.receipt = posted;
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    expect(await screen.findByRole('heading', { name: posted.number! })).toBeInTheDocument();
  });
});

describe('posted receipt', () => {
  // US-05-08-AC2
  it('shows its batches and accepted short dates, and prints on A4', async () => {
    server.receipt = { ...posted, lines: [{ ...posted.lines[0], remainingShelfLifeDays: 142, shelfLifeOverrideReason: 'Supplier takes it back', shelfLifeOverrideBy: 'u1' }] };
    const print = vi.fn();
    vi.stubGlobal('print', print);
    openAs(`${PAGE}/r1`, { permissions: reader });
    const row = within(await screen.findByRole('table', { name: 'Lines' })).getAllByRole('row')[1];
    for (const text of ['ab123', '11/2028', '220', 'EGP 102.00', 'EGP 969.00', 'EGP 4.4045', 'Accepted with a shelf life in days of 142. Reason: Supplier takes it back']) expect(row).toHaveTextContent(text);
    expect(screen.queryByRole('button', { name: 'Reverse' })).not.toBeInTheDocument();
    await userEvent.click(button('Print A4'));
    expect(print).toHaveBeenCalled();
    window.dispatchEvent(new Event('afterprint'));
  });

  // US-05-07-AC1, US-05-07-AC2, US-05-07-AC5
  it('is reversed with a reason, as long as its stock is still there', async () => {
    server.receipt = posted;
    openAs(`${PAGE}/r1`, { permissions: manager });
    await userEvent.click(await screen.findByRole('button', { name: 'Reverse' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'too short');
    await userEvent.click(dialog().getByRole('button', { name: 'Reverse' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    api.on(`POST ${RECEIPT}/reverse`, () => ({ status: 422, body: { code: 'PROCUREMENT.RECEIPT_QUANTITY_CONSUMED', lines: [{ lineId: 'l1', batchId: 'b', required: 220, available: 210 }] } }));
    await userEvent.type(dialog().getByLabelText('Reason'), ', duplicate entry');
    await userEvent.click(dialog().getByRole('button', { name: 'Reverse' }));
    expect(await dialog().findByText('Units needed: 220. Available: 210.')).toBeInTheDocument();
    api.on(`POST ${RECEIPT}/reverse`, () => ({ body: { ...posted, status: 'Reversed', reversedAt: '2026-12-24T09:00:00Z', reversedBy: 'u1', reversalReason: 'Duplicate entry' }, etag: '10' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Reverse' }));
    expect(await screen.findByText('Duplicate entry')).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${RECEIPT}/reverse`);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
    expect(screen.queryByRole('button', { name: 'Reverse' })).not.toBeInTheDocument();
  });

  it('shows a draft without the editor to a user who only reads', async () => {
    openAs(`${PAGE}/r1`, { permissions: reader });
    expect(await screen.findByRole('table', { name: 'Lines' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save the draft' })).not.toBeInTheDocument();
  });
});

describe('lists', () => {
  // US-05-08-AC1
  it('filters the receipts in the address', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([{ ...posted, businessDate: '2026-12-24', lineCount: 2 }, { ...draft, id: 'r2', businessDate: null, lineCount: 1 }]) }));
    openAs(`${PAGE}?supplierId=s1&from=2026-10-01&to=2026-10-31`, { permissions: keeper });
    expect(await screen.findByRole('link', { name: posted.number! })).toHaveAttribute('href', `${PAGE}/r1`);
    expect(screen.getByRole('link', { name: 'Draft of 20/12/2026' })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Supplier' })).toHaveValue('United Pharmacists'));
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Posted');
    await waitFor(() => expect(Object.fromEntries(api.sent(`GET ${LIST}`).at(-1)!.url.searchParams)).toEqual({ status: 'Posted', supplierId: 's1', from: '2026-10-01', to: '2026-10-31' }));
  });

  // US-05-08-AC3, US-05-08-AC4
  it('shows the purchases of a medicine, and of all branches only to those who may', async () => {
    const purchase = { ...line, receiptId: 'r1', receiptNumber: posted.number, businessDate: '2026-12-24', branchId: 'b1', branchName: 'Main', supplier };
    api.on('GET /branches/b1/purchase-history', () => ({ body: page([purchase]) }));
    api.on('GET /purchase-history', () => ({ body: page([{ ...purchase, branchId: 'b2', branchName: 'Second branch' }]) }));
    const { unmount } = openAs('/b/b1/procurement/purchase-history?medicineId=m1', { permissions: reader });
    expect(await screen.findByRole('link', { name: posted.number! })).toBeInTheDocument();
    expect(api.sent('GET /branches/b1/purchase-history')[0].url.searchParams.get('medicineId')).toBe('m1');
    expect(screen.queryByLabelText('Branches')).not.toBeInTheDocument();
    unmount();
    openAs('/b/b1/procurement/purchase-history', { permissions: reader, allBranches: true });
    await userEvent.selectOptions(await screen.findByLabelText('Branches'), 'All branches');
    expect(await screen.findByText('Second branch')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: posted.number! })).toHaveAttribute('href', '/b/b2/procurement/receipts/r1');
  });

  // US-05-04-AC6, US-05-08-AC5
  it('are not open to a cashier', async () => {
    openAs(PAGE, { permissions: ['sales.pos.sell'] });
    expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
    expect(api.sent(`GET ${LIST}`)).toHaveLength(0);
  });

  it('offer no new receipt to a reader', async () => {
    openAs(`${PAGE}/new`, { permissions: reader });
    expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
  });
});

