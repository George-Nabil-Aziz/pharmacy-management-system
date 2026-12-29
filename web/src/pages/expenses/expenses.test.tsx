import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Expense, ExpenseCategory } from './expenses';

stubApi();
beforeEach(() => localStorage.clear());

const LIST = '/branches/b1/expenses';
const PAGE = '/b/b1/expenses';
const manager = { permissions: ['finance.expenses.manage', 'finance.cash.manage', 'reports.finance.read', 'sales.cash-sessions.open-close'] };
const electricity: ExpenseCategory = { id: 'c1', nameAr: 'كهرباء', nameEn: 'Electricity', isActive: true, eTag: '"1"' };
const old: ExpenseCategory = { id: 'c2', nameAr: 'قديم', nameEn: 'Old', isActive: false, eTag: '"2"' };
const expense: Expense = {
  id: 'e1', category: electricity, amount: 150, expenseDate: '2026-11-09', paymentMethod: 'Cash', paymentSource: 'CashDrawer', cashSessionId: 's1', description: 'November bill', referenceNumber: 'E-7', status: 'Approved',
  recordedAt: '2026-11-09T10:00:00Z', recordedByUserId: 'u1', recordedByName: 'منى عادل', attachments: [],
};
const session = { id: 's1', userId: 'u1', status: 'Open' };

function serve() {
  api.on('GET /expense-categories', () => ({ body: { items: [electricity, old] } }));
  api.on(`GET ${LIST}`, () => ({ body: { items: [expense], page: 1, pageSize: 25, totalCount: 1 } }));
  api.on(`GET ${LIST}/e1`, () => ({ body: expense }));
  api.on('GET /branches/b1/cash-sessions/current', () => ({ body: session }));
}

async function fill() {
  await userEvent.selectOptions(await screen.findByLabelText('Category'), 'Electricity');
  await userEvent.type(screen.getByLabelText('Amount (EGP)'), '١٥٠');
  await userEvent.type(screen.getByLabelText('Description'), 'November bill');
}

describe('expenses', () => {
  // US-09-14-AC1, US-09-15-AC1
  it('are paid from the own drawer, in cash', async () => {
    serve();
    api.on(`POST ${LIST}`, () => ({ status: 201, body: expense }));
    openAs(`${PAGE}/new`, manager);
    await fill();
    expect(screen.queryByRole('option', { name: 'Old' })).not.toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Payment method'), 'Card');
    await userEvent.selectOptions(screen.getByLabelText('Paid from'), 'My cash drawer');
    expect(screen.queryByLabelText('Payment method')).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Record the expense' }));

    expect(await screen.findByText('The expense was recorded.')).toBeInTheDocument();
    const [sent] = api.sent(`POST ${LIST}`);
    expect(sent.body).toMatchObject({ expenseCategoryId: 'c1', amount: '150', paymentSource: 'CashDrawer', paymentMethod: 'Cash', description: 'November bill', referenceNumber: null });
    expect(sent.headers.get('Idempotency-Key')).toBeTruthy();
  });

  // US-09-15-AC1
  it('are never paid from a drawer by somebody who cannot have one, such as an accountant', async () => {
    serve();
    const { permissions } = manager;
    openAs(`${PAGE}/new`, { permissions: permissions.filter((p) => p !== 'sales.cash-sessions.open-close') });
    await fill();
    expect(screen.queryByRole('option', { name: 'My cash drawer' })).not.toBeInTheDocument();
  });

  // US-09-15-AC2
  it('say what is missing: a field, an open session, or cash', async () => {
    serve();
    api.on('GET /branches/b1/cash-sessions/current', () => ({ status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    api.on(`POST ${LIST}`, () => ({ status: 422, body: { code: 'FINANCE.CASH_SESSION_NOT_OPEN' } }));
    openAs(`${PAGE}/new`, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Record the expense' }));
    expect(await screen.findByLabelText('Category')).toHaveAttribute('aria-invalid', 'true');
    expect(api.sent(`POST ${LIST}`)).toHaveLength(0);
    await fill();
    await userEvent.selectOptions(screen.getByLabelText('Paid from'), 'My cash drawer');
    expect(await screen.findByRole('link', { name: 'Open a session' })).toHaveAttribute('href', '/b/b1/cash-sessions');
    await userEvent.click(screen.getByRole('button', { name: 'Record the expense' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Open your cash session first');
  });

  it('whose answer was lost are only sent again unchanged and with the same key', async () => {
    serve();
    api.on(`POST ${LIST}`, () => ({ status: 502 }));
    openAs(`${PAGE}/new`, manager);
    await fill();
    await userEvent.click(screen.getByRole('button', { name: 'Record the expense' }));
    expect(await screen.findByText(/It is not known whether this expense was recorded/)).toBeInTheDocument();
    expect(screen.getByLabelText('Description')).toBeDisabled();
    api.on(`POST ${LIST}`, () => ({ status: 201, body: expense }));
    await userEvent.click(screen.getByRole('button', { name: 'Send it again' }));
    expect(await screen.findByText('The expense was recorded.')).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${LIST}`);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
    expect(second.body).toEqual(first.body);
  });

  // US-09-15-AC3: whoever may not take cash is not offered the drawer
  it('offer the drawer only to those who may take cash', async () => {
    serve();
    openAs(`${PAGE}/new`, { permissions: ['finance.expenses.manage'] });
    await screen.findByLabelText('Paid from');
    expect(screen.queryByRole('option', { name: 'My cash drawer' })).not.toBeInTheDocument();
  });

  it('are listed and reversed with a reason, in Arabic too', async () => {
    serve();
    api.on(`POST ${LIST}/e1/reverse`, () => ({ body: { ...expense, status: 'Reversed', reversal: { at: '2026-11-10T10:00:00Z', businessDate: '2026-11-10', byName: 'منى عادل', reason: 'سُجل مرتين', cashSessionId: 's1' } } }));
    openAs(PAGE, manager, 'ar');
    await userEvent.click(await screen.findByRole('link', { name: 'November bill' }));
    await userEvent.click(await screen.findByRole('button', { name: 'اعكس المصروف' }));
    const dialog = within(screen.getByRole('dialog'));
    expect(dialog.getByText(/في درجك/)).toBeInTheDocument();
    await userEvent.type(dialog.getByLabelText('السبب'), 'سُجل مرتين');
    await userEvent.click(dialog.getByRole('button', { name: 'اعكس المصروف' }));
    expect(await screen.findByText('تم عكس المصروف.')).toBeInTheDocument();
    expect(screen.getByText('معكوس')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'اعكس المصروف' })).not.toBeInTheDocument();
  });

  // FR-09-034
  it('have receipts, of the right kind and at most five', async () => {
    serve();
    const file = { id: 'a1', contentType: 'image/png', sizeBytes: 9, createdAt: '2026-11-09T10:00:00Z' };
    api.on(`POST ${LIST}/e1/attachments`, () => ({ status: 201, body: { ...expense, attachments: Array.from({ length: 5 }, (_, i) => ({ ...file, id: `a${i}` })) } }));
    openAs(`${PAGE}/e1`, manager);
    const choose = await screen.findByLabelText('Choose a file');
    await userEvent.upload(choose, new File(['x'], 'x.exe', { type: 'application/x-msdownload' }), { applyAccept: false });
    expect(await screen.findByRole('alert')).toHaveTextContent('Add a photo');
    await userEvent.upload(choose, new File(['x'], 'x.png', { type: 'image/png' }));
    expect(await screen.findAllByRole('button', { name: /^Receipt/ })).toHaveLength(5);
    expect(screen.queryByLabelText('Choose a file')).not.toBeInTheDocument();
  });
});

describe('a large expense', () => {
  const waiting: Expense = { ...expense, cashSessionId: null, status: 'PendingApproval', recordedByUserId: 'u2', recordedByName: 'Ali Samir' };
  const approver = { permissions: [...manager.permissions, 'finance.expenses.approve'] };

  // US-09-16-AC1, BR-09-013
  it('waits: its recorder cannot decide, and it is not called recorded', async () => {
    serve();
    api.on(`POST ${LIST}`, () => ({ status: 201, body: { ...waiting, recordedByUserId: 'u1' } }));
    api.on(`GET ${LIST}/e1`, () => ({ body: { ...waiting, recordedByUserId: 'u1' } }));
    openAs(`${PAGE}/new`, approver);
    await fill();
    await userEvent.click(screen.getByRole('button', { name: 'Record the expense' }));
    expect(await screen.findByText(/somebody else must approve it/)).toBeInTheDocument();
    expect(screen.queryByText('The expense was recorded.')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve the expense' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reverse the expense' })).not.toBeInTheDocument();
  });

  // US-09-16-AC1, AC2, FR-09-036
  it('is approved by somebody else, who learns whose drawer pays and why it cannot', async () => {
    serve();
    api.on(`GET ${LIST}/e1`, () => ({ body: waiting }));
    api.on(`POST ${LIST}/e1/approve`, () => ({ status: 422, body: { code: 'FINANCE.PAYER_SESSION_NOT_OPEN' } }));
    openAs(`${PAGE}/e1`, approver);
    await userEvent.click(await screen.findByRole('button', { name: 'Approve the expense' }));
    const dialog = within(screen.getByRole('dialog'));
    expect(dialog.getByText(/leaves the open cash drawer of Ali Samir/)).toBeInTheDocument();
    await userEvent.click(dialog.getByRole('button', { name: 'Approve the expense' }));
    expect(await dialog.findByRole('alert')).toHaveTextContent('no open cash session');
    api.on(`POST ${LIST}/e1/approve`, () => ({ body: { ...expense, recordedByUserId: 'u2', decision: { at: '2026-11-10T10:00:00Z', byName: 'منى عادل' } } }));
    await userEvent.click(dialog.getByRole('button', { name: 'Approve the expense' }));
    expect(await screen.findByText('The expense was approved.')).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${LIST}/e1/approve`);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
  });

  // US-09-16-AC2, AC3
  it('is rejected with a reason in Arabic, also by somebody who may only decide', async () => {
    api.on(`GET ${LIST}`, () => ({ body: { items: [waiting], page: 1, pageSize: 25, totalCount: 1 } }));
    api.on(`GET ${LIST}/e1`, () => ({ body: waiting }));
    api.on(`POST ${LIST}/e1/reject`, () => ({ body: { ...waiting, status: 'Rejected', decision: { at: '2026-11-10T10:00:00Z', byName: 'منى عادل', reason: 'المبلغ كبير' } } }));
    openAs(PAGE, { permissions: ['finance.expenses.approve'] }, 'ar');
    await userEvent.click(await screen.findByRole('link', { name: 'November bill' }));
    expect(screen.queryByRole('link', { name: 'تسجيل مصروف' })).not.toBeInTheDocument();
    expect(await screen.findByText('ينتظر الموافقة')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'رفض المصروف' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('السبب'), 'المبلغ كبير');
    await userEvent.click(dialog.getByRole('button', { name: 'رفض المصروف' }));
    expect(await screen.findByText('رُفض المصروف.')).toBeInTheDocument();
    expect(screen.getByText('المبلغ كبير')).toBeInTheDocument();
    expect(screen.queryByLabelText('اختر ملفًا')).not.toBeInTheDocument();
    expect(api.sent(`POST ${LIST}/e1/reject`)[0].body).toEqual({ reason: 'المبلغ كبير' });
  });
});

describe('expense categories', () => {
  // FR-09-033
  it('are added, renamed with their version, and taken out of use', async () => {
    serve();
    api.on('POST /expense-categories', () => ({ status: 409, body: { code: 'FINANCE.EXPENSE_CATEGORY_NAME_DUPLICATE' } }));
    api.on('PUT /expense-categories/c1', () => ({ body: electricity }));
    api.on('POST /expense-categories/c1/deactivate', () => ({ body: { ...electricity, isActive: false } }));
    openAs('/expense-categories', manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Add a category' }));
    await userEvent.type(screen.getByLabelText('Name in Arabic'), 'إيجار');
    await userEvent.type(screen.getByLabelText('Name in English'), 'Rent');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Another category has this name.');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    await userEvent.click(screen.getByRole('button', { name: 'Edit: Electricity' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent('PUT /expense-categories/c1')[0].headers.get('If-Match')).toBe('"1"'));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await userEvent.click(screen.getByRole('button', { name: 'Deactivate: Electricity' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Deactivate' }));
    await waitFor(() => expect(api.sent('POST /expense-categories/c1/deactivate')).toHaveLength(1));
  });
});

// US-09-14-AC1
it('the report shows a reversal as a line of its own and the sum of each category', async () => {
  const entry = { expenseId: 'e1', kind: 'Expense', businessDate: '2026-11-09', description: 'November bill', referenceNumber: null, paymentMethod: 'Cash', paymentSource: 'CashDrawer', byName: 'منى عادل' };
  const rent = { id: 'c3', nameAr: 'إيجار', nameEn: 'Rent' };
  const items = [{ entry, category: electricity, count: 1, amount: 150 }, { entry: { ...entry, kind: 'Reversal', businessDate: '2026-11-10' }, category: electricity, count: 0, amount: -150 }];
  api.on('GET /branches/b1/reports/expenses', () => ({ body: { items, totals: { count: 1, amount: 4000, categories: [{ category: rent, count: 1, amount: 4000 }, { category: electricity, count: 1, amount: 0 }] }, page: 1, pageSize: 25, totalCount: 2, meta: { report: 'expenses', from: '2026-11-01', to: '2026-11-10', businessDate: '2026-11-10', currency: 'EGP', dataAsOf: '2026-11-10T08:00:00Z' } } }));
  openAs('/b/b1/reports/expenses', manager);
  const rows = within(await screen.findByRole('table', { name: 'Expenses report' })).getAllByRole('row');
  expect(rows[2]).toHaveTextContent('Reversed');
  expect(rows[2]).toHaveTextContent('-150.00');
  expect(rows[3]).toHaveTextContent('4,000.00');
  expect(screen.getByText('Rent', { selector: 'dt' }).nextElementSibling).toHaveTextContent('4,000.00');
});
