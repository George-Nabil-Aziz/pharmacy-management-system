import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { dayIn } from '../../lib/format';
import { api, openAs, stubApi } from '../../test/app';
import { sourceOf, type Invoice, type InvoiceLine, type InvoiceListItem, type InvoiceMatch, type SourceLine } from './invoices';

stubApi();

const I = 'procurement.supplier-invoices.';
const reader = [`${I}read`, 'procurement.receipts.read', 'procurement.suppliers.read'];
const accountant = [...reader, `${I}manage`];
const manager = [...accountant, `${I}approve-variance`];

const LIST = '/branches/b1/supplier-invoices';
const INVOICE = `${LIST}/i1`;
const PAGE = '/b/b1/procurement/supplier-invoices';
const OPEN = 'GET /branches/b1/suppliers/s1/uninvoiced-receipt-lines';

const supplier = { id: 's1', code: 'SUP-1', nameAr: 'المتحدة للصيادلة', nameEn: 'United Pharmacists', status: 'Active' as const };
const panadol = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol Extra', tradeNameAr: null, strengthText: null };
const line: InvoiceLine = {
  id: 'n1', goodsReceiptLineId: 'l1', receiptId: 'r1', receiptNumber: 'CAI01-RCV-2026-000001', receiptDate: '2026-12-20', medicine: panadol, batchNumber: 'AB1', paidPacks: 5, remainingPacks: 5, invoicedPacks: 3,
  unitCostPerPack: 100, discountPercent: 0, netAmount: 300, taxRate: 14, taxAmount: 42, receiptUnitCostPerPack: 100, receiptDiscountPercent: 10, poUnitCostPerPack: null, priceVariancePercent: 0, isFlagged: false, difference: null,
};
const draft: Invoice = {
  id: 'i1', status: 'Draft', number: null, supplier, supplierInvoiceNumber: 'S-77', invoiceDate: '2026-12-20', dueDate: '2027-01-19', notes: null, subtotalNet: 300, headerDiscountAmount: 0, taxAmount: 42, totalAmount: 342,
  supplierStatedTotal: 342, paidAmount: 0, outstandingAmount: 0, hasVariance: false, varianceReason: null, varianceApprovedBy: null, postedAt: null, postedBy: null, cancelledAt: null, cancelledBy: null, cancellationReason: null,
  lines: [line],
};
const posted: Invoice = { ...draft, status: 'Posted', number: 'CAI01-SINV-2026-000001', outstandingAmount: 342, postedAt: '2026-12-24T08:00:00Z', postedBy: 'u1' };
const fits: InvoiceMatch = {
  hasVariance: false, totalDifference: 0, isTotalFlagged: false, priceTolerancePercent: 2, totalToleranceAmount: 1, lines: [{ lineId: 'n1', receiptUnitCostPerPack: 100, poUnitCostPerPack: null, priceVariancePercent: 0, isFlagged: false, difference: null }],
};
const differs: InvoiceMatch = { ...fits, hasVariance: true, totalDifference: 1.01, isTotalFlagged: true, lines: [{ ...fits.lines[0], priceVariancePercent: 11.11, isFlagged: true, difference: 'Discount' }] };
const first = sourceOf(line);
const second: SourceLine = { ...first, id: 'l2', receiptId: 'r2', receiptNumber: 'CAI01-RCV-2026-000002', medicine: { ...panadol, id: 'm2', tradeNameEn: 'Augmentin' }, batchNumber: 'C7', paidPacks: 2, remainingPacks: 2, unitCostPerPack: 50.5, discountPercent: 0, supplierInvoiceReference: 'S-88' };
const item: InvoiceListItem = { ...posted, isOverdue: true, hasVariance: true };
const page = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, totalCount: items.length });

type Body = { lines: Record<string, unknown>[] } & Record<string, unknown>;
/** The draft on the server and its ETag. */
let server: { invoice: Invoice; etag: number };

beforeEach(() => {
  server = { invoice: draft, etag: 1 };
  const store = () => ({ body: server.invoice, etag: String(++server.etag) });
  api.on(`GET ${INVOICE}`, () => ({ body: server.invoice, etag: String(server.etag) }));
  api.on(`POST ${LIST}`, () => ({ status: 201, ...store() }));
  api.on(`PUT ${INVOICE}`, ({ headers }) => (headers.get('If-Match') === String(server.etag) ? store() : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
  api.on(`POST ${INVOICE}/match`, () => ({ body: fits }));
  api.on(`POST ${INVOICE}/post`, () => ({ body: posted, etag: '9' }));
  api.on(`POST ${INVOICE}/cancel`, ({ body }) => ({ body: { ...server.invoice, status: 'Cancelled', cancelledAt: '2026-12-25T08:00:00Z', cancelledBy: 'u1', cancellationReason: (body as { reason: string }).reason }, etag: '9' }));
  api.on(`GET ${LIST}`, () => ({ body: page([item]) }));
  api.on('GET /suppliers', () => ({ body: page([supplier]) }));
  api.on('GET /suppliers/s1', () => ({ body: { ...supplier, paymentTermsDays: 30 } }));
  api.on(OPEN, ({ url }) => {
    const lines = [first, second].filter((l) => !url.searchParams.get('receiptId') || l.receiptId === url.searchParams.get('receiptId'));
    return { body: { items: lines, totalCount: lines.length } };
  });
});

const button = (name: string) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const lineOf = (name: RegExp) => within(screen.getByRole('group', { name }));
const openDraft = async (permissions = accountant, language: 'ar' | 'en' = 'en') => {
  const app = openAs(`${PAGE}/i1`, { permissions }, language);
  await screen.findByRole('group', { name: /Panadol Extra/ });
  return app;
};
const lastBody = (name: string) => api.sent(name).at(-1)!.body as Body;

describe('editor', () => {
  // US-05-13-AC1, FR-05-036
  it('starts from what the supplier delivered, and sends only what was ticked', async () => {
    openAs(`${PAGE}/new`, { permissions: accountant });
    await userEvent.type(await screen.findByRole('combobox', { name: 'Supplier' }), 'united');
    await userEvent.click(await screen.findByRole('option', { name: 'United Pharmacists' }));
    const number = await screen.findByLabelText("Supplier's invoice number");
    await waitFor(() => expect(number).toHaveFocus());
    expect(screen.getByText(/the payment terms, in days: 30/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Packs')).not.toBeInTheDocument();

    await userEvent.click(button('Save the draft'));
    expect(await screen.findAllByText('This field is required.')).toHaveLength(2);
    await userEvent.keyboard('S-77{Enter}');
    expect(screen.getByLabelText('Invoice date')).toHaveFocus(); // Enter did not send the form
    await userEvent.type(screen.getByLabelText("Total on the supplier's invoice"), '٣٤٢٫٠٠');
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText('Tick at least one received line.')).toBeInTheDocument();
    expect(api.sent(`POST ${LIST}`)).toHaveLength(0);

    await userEvent.click(lineOf(/^Panadol Extra, batch AB1/).getByRole('checkbox'));
    const packs = lineOf(/^Panadol Extra/).getByLabelText('Packs');
    expect(packs).toHaveValue('5');
    await userEvent.clear(packs);
    await userEvent.type(packs, '3');
    await userEvent.clear(lineOf(/^Panadol Extra/).getByLabelText('Discount %'));
    await userEvent.click(button('Save the draft'));

    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect(lastBody(`POST ${LIST}`)).toEqual({
      supplierId: 's1', supplierInvoiceNumber: 'S-77', invoiceDate: dayIn('Africa/Cairo'), dueDate: null, supplierStatedTotal: '342.00', headerDiscountAmount: '0', notes: '',
      lines: [{ goodsReceiptLineId: 'l1', invoicedPacks: 3, unitCostPerPack: '100', discountPercent: '0' }],
    });
    expect(window.location.pathname).toBe(`${PAGE}/i1`);
    expect(screen.getByLabelText('Due date')).toHaveValue('2027-01-19');
    expect(lineOf(/^Panadol Extra/).getByText('EGP 300.00')).toBeInTheDocument();
    expect(lineOf(/^Panadol Extra/).getByText('Tax 14%: EGP 42.00')).toBeInTheDocument();

    await userEvent.type(packs, '0');
    expect(lineOf(/^Panadol Extra/).getByText('After saving')).toBeInTheDocument();
    fireEvent.keyDown(packs, { key: 's', code: 'KeyS', ctrlKey: true });
    await waitFor(() => expect(lastBody(`PUT ${INVOICE}`).lines[0].invoicedPacks).toBe(30));
    expect(api.sent(`GET ${INVOICE}`)).toHaveLength(0);
  });

  it('is filled in from a receipt', async () => {
    openAs(`${PAGE}/new?supplierId=s1&receiptId=r2`, { permissions: accountant });
    expect(await screen.findByLabelText("Supplier's invoice number")).toHaveValue('S-88');
    expect(lineOf(/^Augmentin/).getByLabelText('Packs')).toHaveValue('2');
    expect(lineOf(/^Augmentin/).getByLabelText('Price per pack')).toHaveValue('50.5');
    expect(lineOf(/^Panadol Extra/).queryByLabelText('Packs')).not.toBeInTheDocument();
    await userEvent.click(button('Whole receipt CAI01-RCV-2026-000001'));
    expect(lineOf(/^Panadol Extra/).getByLabelText('Discount %')).toHaveValue('10');

    await userEvent.click(button('Another supplier'));
    await userEvent.click(dialog().getByRole('button', { name: 'Another supplier' }));
    expect(await screen.findByRole('combobox', { name: 'Supplier' })).toBeInTheDocument();
  });

  // US-05-13-AC2
  it('shows a refusal at its line, although the server counts only the lines of the invoice', async () => {
    openAs(`${PAGE}/new?supplierId=s1&receiptId=r2`, { permissions: accountant });
    await userEvent.type(await screen.findByLabelText("Total on the supplier's invoice"), '101');
    const code = 'PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED';
    api.on(OPEN, () => ({ body: { items: [], totalCount: 0 } }));
    api.on(`POST ${LIST}`, () => ({ status: 422, body: { code, errors: { 'lines[0].invoicedPacks': [code] }, remainingPacks: { l2: 1 } } }));
    await userEvent.click(button('Save the draft'));
    const refused = lineOf(/^Augmentin/);
    expect(await refused.findByText('These are more packs than were received and not invoiced yet.')).toBeInTheDocument();
    expect(refused.getByText(/Not invoiced: 1 of 2 packs/)).toBeInTheDocument();
    expect(screen.getByText('Lines with a mistake: 1. Correct them and try again.')).toBeInTheDocument();
  });

  it('checks the numbers of the ticked lines only', async () => {
    openAs(`${PAGE}/new?supplierId=s1&receiptId=r2`, { permissions: accountant });
    await userEvent.type(await screen.findByLabelText("Total on the supplier's invoice"), '101');
    await userEvent.clear(lineOf(/^Augmentin/).getByLabelText('Packs'));
    await userEvent.type(lineOf(/^Augmentin/).getByLabelText('Discount %'), '101');
    await userEvent.click(button('Save the draft'));
    expect(await lineOf(/^Augmentin/).findByText('Enter a whole number of packs, more than zero.')).toBeInTheDocument();
    expect(lineOf(/^Augmentin/).getByText('The discount cannot be more than the whole amount.')).toBeInTheDocument();
    await userEvent.click(lineOf(/^Augmentin/).getByRole('checkbox'));
    await userEvent.click(lineOf(/^Panadol/).getByRole('checkbox'));
    await userEvent.click(button('Save the draft'));
    await waitFor(() => expect(lastBody(`POST ${LIST}`).lines).toHaveLength(1));
  });

  // US-05-13-AC2; also what happens after the answer to the first attempt was lost
  it('shows the way to the invoice that has the same number', async () => {
    openAs(`${PAGE}/new?supplierId=s1&receiptId=r2`, { permissions: accountant });
    await userEvent.type(await screen.findByLabelText("Total on the supplier's invoice"), '101');
    api.on(`POST ${LIST}`, () => ({ status: 409, body: { code: 'PROCUREMENT.SUPPLIER_INVOICE_NUMBER_DUPLICATE' } }));
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByRole('link', { name: 'Show the invoice with this number' })).toHaveAttribute('href', `${PAGE}?supplierId=s1&number=S-88`);
  });

  it('keeps what was typed when somebody else changed the draft, and asks before it is lost', async () => {
    await openDraft();
    await userEvent.type(screen.getByLabelText('Notes'), 'Mine');
    server.etag = 5;
    await userEvent.click(button('Save the draft'));
    await userEvent.click(await screen.findByRole('button', { name: 'Save what I typed' }));
    await waitFor(() => expect(screen.getByText(/The draft is saved/)).toBeInTheDocument());
    expect(lastBody(`PUT ${INVOICE}`).notes).toBe('Mine');

    await userEvent.type(screen.getByLabelText('Notes'), '!');
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    expect(dialog().getByText(/what you typed since the last save is lost/)).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Stay on this page' }));
    expect(screen.getByLabelText('Notes')).toHaveValue('Mine!');
  });

  it('is only for those who manage invoices', async () => {
    openAs(`${PAGE}/new`, { permissions: reader });
    expect(await screen.findByText(/You do not have permission/)).toBeInTheDocument();
  });
});

describe('posting', () => {
  // US-05-14-AC1
  it('posts an invoice that fits after a confirmation, and repeats a lost request with the same key', async () => {
    await openDraft();
    api.on(`POST ${INVOICE}/post`, () => ({ status: 503, body: { code: 'COMMON.LOCK_TIMEOUT' } }));
    await userEvent.click(button('Post'));
    await userEvent.click(await dialogButton('Post the invoice'));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    api.on(`POST ${INVOICE}/post`, () => ({ body: posted, etag: '9' }));
    await userEvent.click(button('Post'));
    await userEvent.click(await dialogButton('Post the invoice'));

    expect(await screen.findByRole('heading', { level: 1, name: posted.number! })).toBeInTheDocument();
    expect(screen.getByText(/Posted. The amount was added/)).toBeInTheDocument();
    const sent = api.sent(`POST ${INVOICE}/post`);
    expect(sent.map((r) => [r.body, r.headers.get('If-Match')])).toEqual([[{ varianceReason: null }, '1'], [{ varianceReason: null }, '1']]);
    expect(new Set(sent.map((r) => r.headers.get('Idempotency-Key'))).size).toBe(1);
    expect(api.sent(`PUT ${INVOICE}`)).toHaveLength(0); // nothing was changed
  });

  // US-05-14-AC1
  it('asks for a reason when the invoice differs', async () => {
    api.on(`POST ${INVOICE}/match`, () => ({ body: differs }));
    await openDraft(manager);
    await userEvent.click(button('Post'));
    expect(await screen.findByText(/Price on the invoice: EGP 100.00. On the receipt: EGP 100.00. Discount on the invoice: 0%. On the receipt: 10%./)).toBeInTheDocument();
    expect(dialog().getByText('The discount differs:')).toBeInTheDocument();
    expect(dialog().getByText('+11.11%')).toBeInTheDocument();
    expect(dialog().getByText(/Difference: EGP 1.01/)).toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Reason for accepting the difference'), 'short');
    await userEvent.click(dialog().getByRole('button', { name: 'Post the invoice' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    expect(api.sent(`POST ${INVOICE}/post`)).toHaveLength(0);
    await userEvent.type(dialog().getByLabelText('Reason for accepting the difference'), ' supply this month');
    await userEvent.click(dialog().getByRole('button', { name: 'Post the invoice' }));
    await waitFor(() => expect(lastBody(`POST ${INVOICE}/post`)).toEqual({ varianceReason: 'short supply this month' }));
  });

  it('asks for the reason too when the tolerance changed after the comparison', async () => {
    api.on(`POST ${INVOICE}/post`, () => ({ status: 409, body: { code: 'PROCUREMENT.INVOICE_VARIANCE_APPROVAL_REQUIRED', match: differs } }));
    await openDraft(manager);
    await userEvent.click(button('Post'));
    await userEvent.click(await dialogButton('Post the invoice'));
    expect(await screen.findByLabelText('Reason for accepting the difference')).toBeInTheDocument();
  });

  // US-05-14-AC2
  it('tells who may not accept a difference to ask the manager', async () => {
    api.on(`POST ${INVOICE}/match`, () => ({ body: differs }));
    await openDraft(accountant, 'ar');
    await userEvent.click(button('ترحيل'));
    expect(await screen.findByText(/اطلب من المدير ترحيلها/)).toBeInTheDocument();
    expect(dialog().getAllByRole('button').map((b) => b.textContent)).toEqual(['إغلاق']);
  });
});

const dialogButton = async (name: string) => within(await screen.findByRole('dialog')).findByRole('button', { name });

describe('finished invoice', () => {
  const open = async (invoice: Invoice, permissions = accountant) => {
    server.invoice = invoice;
    openAs(`${PAGE}/i1`, { permissions });
    await screen.findByRole('table', { name: 'Invoice lines' });
  };

  // US-05-15-AC1, US-05-15-AC2
  it('is cancelled once with a reason', async () => {
    await open({ ...posted, hasVariance: true, varianceReason: 'Agreed by phone', varianceApprovedBy: 'u1' });
    expect(screen.getByText('Agreed by phone')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'CAI01-RCV-2026-000001' })).toHaveAttribute('href', '/b/b1/procurement/receipts/r1');
    const answer = api.handlers[`POST ${INVOICE}/cancel`];
    api.on(`POST ${INVOICE}/cancel`, () => ({ status: 503, body: { code: 'COMMON.LOCK_TIMEOUT' } }));
    await userEvent.click(button('Cancel the invoice'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Entered for the wrong delivery');
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel the invoice' }));
    await dialog().findByRole('alert');
    api.on(`POST ${INVOICE}/cancel`, answer);
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel the invoice' }));

    expect(await screen.findByText('The invoice was cancelled.')).toBeInTheDocument();
    expect(screen.getByText('Entered for the wrong delivery')).toBeInTheDocument();
    expect(new Set(api.sent(`POST ${INVOICE}/cancel`).map((r) => r.headers.get('Idempotency-Key'))).size).toBe(1);
    expect(screen.queryByRole('button', { name: 'Cancel the invoice' })).not.toBeInTheDocument();
  });

  it.each([['Price', 'The price differs:'], ['Discount', 'The discount differs:'], ['Both', 'The price and the discount differ:']] as const)('says what differs: %s', async (difference, text) => {
    await open({ ...posted, hasVariance: true, varianceReason: 'Agreed by phone', varianceApprovedBy: 'u1', lines: [{ ...line, priceVariancePercent: 11.11, isFlagged: true, difference }] });
    const table = within(screen.getByRole('table', { name: 'Invoice lines' }));
    expect(table.getByText(text)).toBeInTheDocument();
    expect(table.getByText('+11.11%')).toBeInTheDocument();
  });

  it('is not cancelled while it has a payment, nor by those who only read', async () => {
    await open({ ...posted, status: 'PartiallyPaid', paidAmount: 100, outstandingAmount: 242 });
    expect(screen.getByText(/Reverse the payment first/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel the invoice' })).not.toBeInTheDocument();
  });

  it('shows a draft to those who only read', async () => {
    await open(draft, reader);
    expect(screen.getByRole('heading', { level: 1, name: 'Draft: S-77' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Cancel|Save/ })).not.toBeInTheDocument();
  });

  it('is printed on A4', async () => {
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    vi.stubGlobal('CSSStyleSheet', class { replaceSync = () => undefined; });
    Object.defineProperty(document, 'adoptedStyleSheets', { value: [], writable: true, configurable: true });
    await open(posted);
    await userEvent.click(button('Print A4'));
    expect(print).toHaveBeenCalledOnce();
    expect(document.documentElement.dataset.paper).toBe('A4');
  });

  it('cancels a draft from the editor', async () => {
    await openDraft();
    await userEvent.type(screen.getByLabelText('Notes'), 'Not saved');
    await userEvent.click(button('Cancel the draft'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Typed for the wrong supplier');
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel the draft' }));
    expect(await screen.findByText('The invoice was cancelled.')).toBeInTheDocument();
  });
});

describe('lists and links', () => {
  it('filters the list and shows what needs attention', async () => {
    openAs(PAGE, { permissions: accountant });
    const table = within(await screen.findByRole('table', { name: 'Supplier invoices' }));
    expect(table.getByText('Overdue')).toBeInTheDocument();
    expect(table.getByText('Differs')).toBeInTheDocument();
    expect(table.getByRole('link', { name: 'S-77' })).toHaveAttribute('href', `${PAGE}/i1`);
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Posted');
    fireEvent.change(screen.getByLabelText('Invoice date from'), { target: { value: '2026-12-01' } });
    await waitFor(() => expect(api.sent(`GET ${LIST}`).at(-1)!.url.search).toBe('?status=Posted&from=2026-12-01'));
    expect(screen.getByRole('link', { name: 'New supplier invoice' })).toBeInTheDocument();
  });

  it('has an error state with a second try', async () => {
    api.on(`GET ${LIST}`, () => ({ status: 403, body: { code: 'IDENTITY.PERMISSION_DENIED' } }));
    openAs(PAGE, { permissions: reader });
    expect(await screen.findByRole('button', { name: 'Try again' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New supplier invoice' })).not.toBeInTheDocument();
  });

  // FR-05-038
  it('leads from a posted receipt to its invoices and to a new one', async () => {
    const receiptLine = {
      id: 'l1', medicine: panadol, packSize: 20, batchNumber: 'AB1', expiryDate: '2028-11-30', manufactureDate: null, paidPacks: 5, bonusPacks: 0, unitCostPerPack: 100, discountPercent: 10, netAmount: 450,
      receivedBaseUnits: 100, effectiveUnitCost: 4.5, remainingShelfLifeDays: 700, shelfLifeOverrideReason: null, shelfLifeOverrideBy: null, invoicedPaidPacks: 3,
    };
    const receipt = {
      id: 'r1', status: 'Posted', number: 'CAI01-RCV-2026-000001', supplier, supplierDeliveryNoteNumber: null, supplierInvoiceReference: null, supplierDeliveryDate: '2026-12-20', notes: null, totalNetAmount: 450,
      postedAt: '2026-12-20T08:00:00Z', postedBy: 'u1', reversedAt: null, reversedBy: null, reversalReason: null, createdAt: '2026-12-20T08:00:00Z', invoicingStatus: 'PartiallyInvoiced', lines: [receiptLine],
    };
    api.on('GET /branches/b1/goods-receipts/r1', () => ({ body: receipt, etag: '1' }));
    const app = openAs('/b/b1/procurement/receipts/r1', { permissions: accountant });
    expect(await screen.findByRole('link', { name: 'Invoice this receipt' })).toHaveAttribute('href', `${PAGE}/new?supplierId=s1&receiptId=r1`);
    expect(screen.getByText('Partly invoiced')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'S-77' })).toBeInTheDocument();
    expect(api.sent(`GET ${LIST}`)[0].url.searchParams.get('goodsReceiptId')).toBe('r1');

    app.unmount();
    api.requests = [];
    openAs('/b/b1/procurement/receipts/r1', { permissions: ['procurement.receipts.read'] });
    await screen.findByRole('heading', { level: 1, name: 'CAI01-RCV-2026-000001' });
    expect(screen.queryByText('Partly invoiced')).not.toBeInTheDocument();
    expect(api.sent(`GET ${LIST}`)).toHaveLength(0);
  });
});
