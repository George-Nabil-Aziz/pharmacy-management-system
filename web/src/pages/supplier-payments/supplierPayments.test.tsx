import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import { readAllocations, type OpenInvoice, type Payment } from './payments';

stubApi();
beforeEach(() => localStorage.clear());

const supplier = { id: 's1', code: 'SUP-00001', nameAr: 'ابن سينا فارما', nameEn: 'Ibnsina Pharma', status: 'Active' as const };
const invoices = (amount: number): OpenInvoice[] => [
  { id: 'i1', number: 'CAI01-SINV-2026-000001', supplierInvoiceNumber: 'A-1', dueDate: '2026-11-01', isOverdue: true, outstandingAmount: 500, proposedAmount: Math.min(amount, 500) },
  { id: 'i2', number: 'CAI01-SINV-2026-000002', supplierInvoiceNumber: 'A-2', dueDate: '2030-01-01', isOverdue: false, outstandingAmount: 300, proposedAmount: Math.min(Math.max(amount - 500, 0), 300) },
];
const payment: Payment = {
  id: 'p1', number: 'CAI01-SPY-2026-000007', status: 'Recorded', supplier, paymentDate: '2026-12-20', method: 'BankTransfer', amount: 600, allocatedAmount: 350, unallocatedAmount: 250, bankReference: 'TR-44', chequeNumber: null,
  chequeBankName: null, chequeDueDate: null, notes: null, recordedAt: '2026-12-20T10:00:00Z', recordedByName: 'Mona Adel', reversedAt: null, reversedByName: null, reversalReason: null,
  allocations: [{ id: 'a1', supplierInvoiceId: 'i0', invoiceNumber: 'CAI01-SINV-2026-000009', supplierInvoiceNumber: 'A-0', dueDate: '2026-11-01', amount: 350 }],
};
const read = ['procurement.suppliers.read', 'procurement.supplier-ledger.read'];
const pay = [...read, 'procurement.supplier-payments.create'];
const list = '/branches/b1/supplier-payments';
const page = '/b/b1/procurement/supplier-payments';

function serve() {
  api.on('GET /suppliers', () => ({ body: { items: [supplier], page: 1, pageSize: 20, totalCount: 1 } }));
  api.on('GET /suppliers/s1', () => ({ body: { ...supplier, contacts: [] }, etag: '1' }));
  api.on('GET /branches/b1/suppliers/s1/open-invoices', ({ url }) => ({ body: { items: invoices(Number(url.searchParams.get('amount') ?? 0)), totalOutstanding: 800, balance: 800, unallocatedPayments: 0 } }));
  api.on(`GET ${list}`, () => ({ body: { items: [payment], page: 1, pageSize: 25, totalCount: 1 } }));
  api.on(`GET ${list}/p1`, () => ({ body: payment }));
}
const paid = () => api.sent(`POST ${list}`);
const dialog = () => within(screen.getByRole('dialog'));

describe('allocations', () => {
  it('are read from the table without floating point errors', () => {
    const [a, b] = invoices(0);
    expect(readAllocations([a, b], { i1: '٠٫١', i2: '0.2' })).toEqual({ body: [{ supplierInvoiceId: 'i1', amount: '0.1' }, { supplierInvoiceId: 'i2', amount: '0.2' }], total: 30, errors: {} });
    expect(readAllocations([a, b], { i1: '500.01', i2: 'x' }).errors).toEqual({ i1: 'PROCUREMENT.ALLOCATION_EXCEEDS_OUTSTANDING', i2: 'PROCUREMENT.PAYMENT_AMOUNT_INVALID' });
  });
});

describe('supplier payments', () => {
  it('US-05-18-AC1: propose the oldest due invoices first, and send what the user sees', async () => {
    serve();
    api.on(`POST ${list}`, () => ({ status: 201, body: payment }));
    openAs(`${page}/new?supplierId=s1`, { permissions: pay });
    await userEvent.type(await screen.findByLabelText('Amount (EGP)'), '600');
    await waitFor(() => expect(screen.getByLabelText('Amount for invoice A-2')).toHaveValue('100'));
    expect(screen.getByLabelText('Amount for invoice A-1')).toHaveValue('500');
    expect(screen.getByText('We owe')).toHaveTextContent('800.00');
    await userEvent.selectOptions(screen.getByLabelText('Method'), 'Bank transfer');
    await userEvent.click(screen.getByRole('button', { name: 'Record the payment' }));
    expect(await screen.findByLabelText('Transfer reference')).toHaveAccessibleDescription(/Complete the details/);
    await userEvent.type(screen.getByLabelText('Transfer reference'), 'TR-44');
    await userEvent.click(screen.getByRole('button', { name: 'Record the payment' }));

    expect(await screen.findByText('The payment was recorded.')).toBeInTheDocument();
    expect(paid()).toHaveLength(1);
    expect(paid()[0].body).toMatchObject({ supplierId: 's1', method: 'BankTransfer', amount: '600', bankReference: 'TR-44', allocations: [{ supplierInvoiceId: 'i1', amount: '500' }, { supplierInvoiceId: 'i2', amount: '100' }] });
    expect(paid()[0].body).not.toHaveProperty('chequeNumber');
    expect(paid()[0].headers.get('Idempotency-Key')).toBeTruthy();
  });

  it('US-05-18-AC2: let the user change the amounts, but not above what is open or paid', async () => {
    serve();
    openAs(`${page}/new?supplierId=s1`, { permissions: pay });
    await userEvent.type(await screen.findByLabelText('Amount (EGP)'), '600');
    const second = await screen.findByLabelText('Amount for invoice A-2');
    await waitFor(() => expect(second).toHaveValue('100'));
    await userEvent.clear(second);
    await userEvent.type(second, '301');
    expect(second).toHaveAccessibleDescription('The amount is more than what is open on the invoice.');
    await userEvent.clear(second);
    await userEvent.type(second, '300');
    expect(screen.getByRole('alert')).toHaveTextContent('The invoices together get more than is available in the payment.');
    await userEvent.click(screen.getByRole('button', { name: 'Record the payment' }));
    expect(paid()).toHaveLength(0);
    await userEvent.click(screen.getByRole('button', { name: 'Oldest first' }));
    expect(screen.getByLabelText('Amount for invoice A-2')).toHaveValue('100');
    // A cash payment has no link with the drawer (OD-05-05).
    expect(screen.getByLabelText('Method')).toHaveAccessibleDescription(/does not change any cash drawer/);
  });

  it('are sent again unchanged after a lost answer, also after the page was loaded again', async () => {
    serve();
    api.on(`POST ${list}`, () => ({ status: 502 }));
    const first = openAs(`${page}/new?supplierId=s1`, { permissions: pay });
    await userEvent.type(await screen.findByLabelText('Amount (EGP)'), '50');
    await waitFor(() => expect(screen.getByLabelText('Amount for invoice A-1')).toHaveValue('50'));
    await userEvent.click(screen.getByRole('button', { name: 'Record the payment' }));
    expect(await screen.findByText('We do not know whether this payment was recorded')).toBeInTheDocument();
    first.unmount();

    api.on(`POST ${list}`, () => ({ status: 201, body: payment }));
    openAs(`${page}/new`, { permissions: pay });
    await userEvent.click(await screen.findByRole('button', { name: 'Send the same payment again' }));
    expect(await screen.findByText('The payment was recorded.')).toBeInTheDocument();
    expect(paid()).toHaveLength(2);
    expect(paid()[1].body).toEqual(paid()[0].body);
    expect(paid()[1].headers.get('Idempotency-Key')).toBe(paid()[0].headers.get('Idempotency-Key'));
    expect(Object.keys(localStorage).filter((name) => name.startsWith('pms-unconfirmed'))).toEqual([]);
  });

  it('warn before typed values are lost', async () => {
    serve();
    openAs(`${page}/new?supplierId=s1`, { permissions: pay });
    await userEvent.type(await screen.findByLabelText('Amount (EGP)'), '5');
    await userEvent.click(screen.getByRole('link', { name: 'Cancel' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Stay on this page' }));
    expect(screen.getByLabelText('Amount (EGP)')).toHaveValue('5');
  });

  it('US-05-19-AC1: use what is left for an invoice', async () => {
    serve();
    api.on(`POST ${list}/p1/allocations`, () => ({ body: { ...payment, allocatedAmount: 600, unallocatedAmount: 0 } }));
    openAs(`${page}/p1`, { permissions: pay });
    await userEvent.click(await screen.findByRole('button', { name: 'Use for invoices' }));
    await waitFor(() => expect(dialog().getByLabelText('Amount for invoice A-1')).toHaveValue('250'));
    await userEvent.click(dialog().getByRole('button', { name: 'Use for invoices' }));
    expect(await screen.findByText('The amount was used for the invoices.')).toBeInTheDocument();
    expect(api.sent(`POST ${list}/p1/allocations`)[0].body).toEqual({ allocations: [{ supplierInvoiceId: 'i1', amount: '250' }] });
    expect(screen.queryByRole('button', { name: 'Use for invoices' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reverse the payment' })).not.toBeInTheDocument();
  });

  it('US-05-19-AC1, AC2: are reversed with a reason, and say when somebody did it before', async () => {
    serve();
    const reversed: Payment = { ...payment, status: 'Reversed', allocatedAmount: 0, unallocatedAmount: 0, reversedAt: '2026-12-21T10:00:00Z', reversedByName: 'Omar', reversalReason: 'Refused by the bank', allocations: [payment.allocations[0], { ...payment.allocations[0], id: 'a2', amount: -350 }] };
    api.on(`POST ${list}/p1/reverse`, () => ({ status: 409, body: { code: 'PROCUREMENT.PAYMENT_ALREADY_REVERSED' } }));
    openAs(`${page}/p1`, { permissions: [...read, 'procurement.supplier-payments.reverse'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Reverse the payment' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Refused by the bank');
    await userEvent.click(dialog().getByRole('button', { name: 'Reverse the payment' }));
    api.on(`GET ${list}/p1`, () => ({ body: reversed }));
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    expect(await screen.findByText('Taken back by the reversal')).toBeInTheDocument();
    expect(screen.getByText('Refused by the bank')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reverse the payment' })).not.toBeInTheDocument();
  });

  it('are printed as a voucher and listed with filters', async () => {
    serve();
    const print = vi.spyOn(window, 'print').mockReturnValue();
    vi.stubGlobal('CSSStyleSheet', class { replaceSync = vi.fn(); });
    Object.defineProperty(document, 'adoptedStyleSheets', { value: [], writable: true, configurable: true });
    openAs(page, { permissions: read }, 'ar');
    await userEvent.click(await screen.findByLabelText('دفعات بقي منها مبلغ لم يُوزَّع'));
    await waitFor(() => expect(api.sent(`GET ${list}`).at(-1)?.url.search).toBe('?withCredit=true'));
    expect(screen.queryByRole('link', { name: 'تسجيل دفعة لمورد' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('link', { name: 'CAI01-SPY-2026-000007' }));
    await userEvent.click(await screen.findByRole('button', { name: 'طباعة إذن الدفع' }));
    expect(print).toHaveBeenCalled();
    expect(screen.getByText('توقيع المستلم')).toBeInTheDocument();
  });
});

describe('the account of a supplier', () => {
  const entry = { id: 'e1', businessDate: '2026-11-01', type: 'OpeningBalance', branchId: 'b1', branchName: 'Main', documentId: null, number: 'October', debit: 0, credit: 1250, balance: 1250 };
  const statement = {
    openingBalance: 0, totalDebit: 1330, totalCredit: 1250, closingBalance: -80, hasEntries: true, nextCursor: null,
    items: [entry, { ...entry, id: 'e2', type: 'Payment', documentId: 'p1', number: 'CAI01-SPY-2026-000007', debit: 1330, credit: 0, balance: -80 }],
  };

  it('US-05-20-AC1: says in words who owes whom', async () => {
    serve();
    api.on('GET /suppliers/s1/ledger', ({ url }) => (url.searchParams.get('cursor') ? { body: { ...statement, items: [statement.items[1]] } } : { body: { ...statement, items: [entry], nextCursor: '20261101-1' } }));
    openAs('/suppliers/s1', { permissions: [...pay, 'procurement.supplier-ledger.manage'] });
    const table = within(await screen.findByRole('table', { name: 'Account' }));
    expect(screen.getByRole('status')).toHaveTextContent('They owe us EGP 80.00');
    expect(table.getByText('We owe')).toHaveTextContent('1,250.00');
    await userEvent.click(screen.getByRole('button', { name: 'Show more' }));
    expect(await table.findByRole('link', { name: 'CAI01-SPY-2026-000007' })).toHaveAttribute('href', `${page}/p1`);
    expect(api.sent('GET /suppliers/s1/ledger').at(-1)?.url.search).toBe('?branchId=b1&cursor=20261101-1');
    expect(screen.getByRole('link', { name: 'Record a payment' })).toHaveAttribute('href', `${page}/new?supplierId=s1`);
    expect(screen.queryByRole('button', { name: 'Record an opening balance' })).not.toBeInTheDocument();
  });

  it('US-05-20-AC1: takes an opening balance while it is empty; the sign is a choice in words', async () => {
    serve();
    api.on('GET /suppliers/s1/ledger', () => ({ body: { ...statement, totalDebit: 0, totalCredit: 0, closingBalance: 0, hasEntries: false, items: [] } }));
    api.on('POST /branches/b1/suppliers/s1/opening-balance', () => ({ status: 201, body: {} }));
    openAs('/suppliers/s1', { permissions: [...read, 'procurement.supplier-ledger.manage'] });
    await userEvent.click(await screen.findByRole('button', { name: 'Record an opening balance' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await dialog().findByText('Enter an amount other than zero, with at most 2 decimals.')).toBeInTheDocument();
    await userEvent.selectOptions(dialog().getByLabelText('Who owes it?'), 'The supplier owes us');
    await userEvent.type(dialog().getByLabelText('Amount (EGP)'), '80');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('The opening balance was recorded.')).toBeInTheDocument();
    expect(api.sent('POST /branches/b1/suppliers/s1/opening-balance')[0].body).toMatchObject({ amount: '-80', reference: null });
  });
});

describe('the aging report', () => {
  const row = { supplier, openingBalance: 0, notDue: 100, days1To30: 200, days31To60: 300, days61To90: 0, over90: 400, unappliedCredits: 50, balance: 950, overdue: 900 };
  const report = { items: [row], totals: { ...row, supplier: null }, page: 1, pageSize: 25, totalCount: 1, meta: { report: 'supplier-aging', businessDate: '2026-12-28', asOf: '2026-11-30', currency: 'EGP', dataAsOf: '2026-12-28T10:00:00Z' } };

  it('US-05-21-AC1: shows a day of the past, and all branches only to those who may see them', async () => {
    api.on('GET /branches/b1/supplier-aging', () => ({ body: report }));
    api.on('GET /supplier-aging', () => ({ body: report }));
    const branches = ['b1', 'b2'].map((id) => ({ id, code: id, name: id, timeZone: 'Africa/Cairo', isDefault: id === 'b1' }));
    openAs('/b/b1/reports/supplier-aging?asOf=2026-11-30', { permissions: [...read, 'reports.organization.read'], allBranches: true, branches });
    expect(await screen.findByRole('link', { name: 'Ibnsina Pharma' })).toHaveAttribute('href', '/suppliers/s1?branch=b1');
    expect(api.sent('GET /branches/b1/supplier-aging')[0].url.search).toBe('?asOf=2026-11-30');
    expect(screen.queryByRole('button', { name: 'Download CSV file' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByLabelText('All branches together'));
    await waitFor(() => expect(api.sent('GET /supplier-aging')).toHaveLength(1));
    await waitFor(() => expect(screen.getByRole('link', { name: 'Ibnsina Pharma' })).toHaveAttribute('href', '/suppliers/s1?branch=all'));
  });
});
