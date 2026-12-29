import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useSession } from '../../auth/session';
import { api, openAs, stubApi } from '../../test/app';
import { countedPiastres, poundsText, type CashReport, type CashSession } from './cash';

stubApi();
beforeEach(() => localStorage.clear());

const PATH = '/branches/b1/cash-sessions';
const PAGE = '/b/b1/cash-sessions';
const cashier = ['sales.cash-sessions.open-close'];
const manager = [...cashier, 'sales.cash-sessions.manage', 'finance.cash.manage'];

const session: CashSession = { id: 'c1', userId: 'u1', userName: 'منى عادل', status: 'Open', openedAt: '2026-12-24T08:00:00Z', openingBusinessDate: '2026-12-24', openingFloat: 500, refusedCounts: 0 };
const closed: CashSession = {
  ...session, status: 'Closed', refusedCounts: 2,
  closing: { type: 'Normal', closedAt: '2026-12-24T16:00:00Z', closedByName: 'منى عادل', countedCash: 1824, denominations: [{ denomination: 200, count: 9 }], expectedCash: 1826.03, variance: -2.03, varianceNote: null, forceCloseReason: null },
};
const report = (s: CashSession): CashReport => ({ type: s.closing ? 'Z' : 'X', session: s, openingFloat: 500, cashSales: 1326.03, cashVoids: 0, cashRefunds: 0, cashIn: 0, cashOut: 0, expensePayouts: 0, expensePayoutReversals: 0, expectedCash: 1826.03,
  sales: { saleCount: 14, grossAmount: 1490.03, discountAmount: 50, taxes: [{ ratePercent: 14, netAmount: 285.71, taxAmount: 40, returnedNetAmount: 20, returnedTaxAmount: 2.8 }, { ratePercent: 0, netAmount: 1114.32, taxAmount: 0, returnedNetAmount: 0, returnedTaxAmount: 0 }], totalAmount: 1440.03, voidCount: 1, voidAmount: 50, returnCount: 2, returnTotalAmount: 70, netSalesAmount: 1201.75, payments: [{ method: 'Cash', received: 1326.03, voided: 0, refunded: 0 }, { method: 'Card', received: 114, voided: 0, refunded: 0 }] },
});

function serve(s: CashSession) {
  api.on(`GET ${PATH}/c1`, () => ({ body: s }));
  api.on(`GET ${PATH}/c1/report`, () => ({ body: report(s) }));
}

describe('counted cash', () => {
  it('is added up in whole piastres', () => {
    expect(countedPiastres(['9', '', '', '1', '', '', '4', '', '3'])).toBe(182_475);
    expect(countedPiastres(['', ''])).toBeNull();
    expect(poundsText(182_475)).toBe('1824.75');
    expect(poundsText(5)).toBe('0.05');
  });
});

describe('own session', () => {
  it('opens once, even when the answer to the first attempt was lost', async () => {
    let opened = false;
    let lost = true;
    api.on(`GET ${PATH}/current`, () => (opened ? { body: session } : { status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    api.on(`POST ${PATH}`, () => {
      if (lost) {
        lost = false;
        throw new Error('connection lost');
      }
      opened = true;
      return { status: 201, body: session };
    });
    openAs(PAGE, { permissions: cashier }, 'ar');
    await userEvent.type(await screen.findByLabelText('رصيد البداية (جنيه)'), '٥٠٠');
    await userEvent.click(screen.getByRole('button', { name: 'فتح الجلسة' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('تعذّر الوصول إلى الخادم');
    await userEvent.click(screen.getByRole('button', { name: 'فتح الجلسة' }));
    expect(await screen.findByRole('link', { name: 'إغلاق الجلسة' })).toHaveAttribute('href', `${PAGE}/c1/close`);
    const keys = api.sent(`POST ${PATH}`).map((r) => r.headers.get('Idempotency-Key'));
    expect(keys[0]).toMatch(/^[0-9a-f-]{36}$/);
    expect(keys[1]).toBe(keys[0]);
    expect(api.sent(`POST ${PATH}`)[0].body).toEqual({ openingFloat: '500' });
    expect(api.sent(`GET ${PATH}`)).toHaveLength(0); // the history is for managers
  });

  it('is counted blind: no report before, and a difference is only said to exist', async () => {
    serve(session);
    api.on(`POST ${PATH}/c1/close`, ({ body }) => ((body as { varianceNote: string | null }).varianceNote ? { body: closed } : { status: 422, body: { code: 'SALES.VARIANCE_REASON_REQUIRED' } }));
    openAs(`${PAGE}/c1`, { permissions: manager });
    expect(await screen.findByText(/^The report and the expected cash appear after/)).toBeInTheDocument();
    expect(api.sent(`GET ${PATH}/c1/report`)).toHaveLength(0); // also for a manager with an open session

    await userEvent.click(screen.getByRole('link', { name: 'Close the session' }));
    await userEvent.type(await screen.findByLabelText(/^Number of .*200\.00/), '٩');
    await userEvent.type(screen.getByLabelText(/^Number of .*0\.25/), '3');
    expect(screen.getByText(/1,800\.75/)).toBeInTheDocument();
    expect(screen.queryByLabelText(/^Total of the counted cash/)).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Explanation of the difference')).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Close the session' }));

    expect(await screen.findByText(/^The amount does not match what is expected/)).toBeInTheDocument();
    serve(closed);
    await userEvent.type(screen.getByLabelText('Explanation of the difference'), 'Gave wrong change');
    await userEvent.click(screen.getByRole('button', { name: 'Close the session' }));
    const z = await screen.findByRole('article', { name: 'Cash closing report (Z)' });
    expect(z).toHaveTextContent(/2\.03 missing/);
    expect(within(z).getByText('Refused counts').nextElementSibling).toHaveTextContent('2'); // US-06-10-AC8
    // US-06-10-AC5
    for (const [label, text] of [['Sales before discounts', 'EGP 1,490.03'], ['Discounts', 'EGP 50.00'], ['Sales at 14%', 'EGP 40.00'], ['Returns at 14%', 'EGP 2.80'], ['Sales at 0%', 'EGP 0.00']]) {
      expect(within(z).getByText(label).nextElementSibling, label).toHaveTextContent(text);
    }
    const sent = api.sent(`POST ${PATH}/c1/close`);
    expect(sent[0].body).toEqual({ countedCash: '1800.75', denominations: [{ denomination: '200.00', count: 9 }, { denomination: '0.25', count: 3 }], varianceNote: null, reason: null });
    expect(sent[1].headers.get('Idempotency-Key')).not.toBe(sent[0].headers.get('Idempotency-Key')); // other data, another operation
  });

  it('forgets a wrong total when the notes are counted instead', async () => {
    serve(session);
    api.on(`POST ${PATH}/c1/close`, () => ({ body: closed }));
    openAs(`${PAGE}/c1/close`, { permissions: cashier });
    await userEvent.type(await screen.findByLabelText(/^Total of the counted cash/), '12,5');
    await userEvent.type(screen.getByLabelText(/^Number of .*200\.00/), '9');
    await userEvent.click(screen.getByRole('button', { name: 'Close the session' }));
    await waitFor(() => expect(api.sent(`POST ${PATH}/c1/close`)).toHaveLength(1));
  });

  it('can be closed with the total alone, which is then required', async () => {
    serve(session);
    api.on(`POST ${PATH}/c1/close`, () => ({ status: 409, body: { code: 'SALES.CASH_SESSION_NOT_OPEN' } }));
    openAs(`${PAGE}/c1/close`, { permissions: cashier });
    await userEvent.click(await screen.findByRole('button', { name: 'Close the session' }));
    expect(await screen.findByText('This field is required.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(/^Total of the counted cash/), '1824.03');
    await userEvent.click(screen.getByRole('button', { name: 'Close the session' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The cash session is closed.');
    expect(api.sent(`POST ${PATH}/c1/close`)[0].body).toMatchObject({ countedCash: '1824.03', denominations: null });
  });
});

describe('session of somebody else', () => {
  const other = { ...session, userId: 'u9', userName: 'علي حسن' };

  it('shows a manager the interim report, takes cash movements and prints', async () => {
    serve(other);
    api.on(`POST ${PATH}/c1/movements`, () => ({ status: 422, body: { code: 'SALES.CASH_OUT_EXCEEDS_AVAILABLE' } }));
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    openAs(`${PAGE}/c1`, { permissions: manager }, 'ar');
    expect(await screen.findByRole('article', { name: 'تقرير الخزينة المؤقت (X)' })).toHaveTextContent('الجلسة ما زالت مفتوحة');
    await userEvent.click(screen.getByRole('button', { name: 'طباعة إيصال 80 مم' }));
    expect(print).toHaveBeenCalledOnce();
    const printRules = () => document.adoptedStyleSheets.flatMap((s) => [...s.cssRules]).map((r) => r.cssText).join(' ');
    expect(printRules()).toContain('size: 80mm');
    window.dispatchEvent(new Event('afterprint'));
    expect(printRules()).toBe('');

    await userEvent.click(screen.getByRole('button', { name: 'إيداع أو سحب نقدية' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.selectOptions(dialog.getByLabelText('العملية'), 'سحب نقدية');
    await userEvent.type(dialog.getByLabelText('المبلغ (جنيه)'), '٩٠٠٠');
    await userEvent.selectOptions(dialog.getByLabelText('الغرض'), 'إيداع في البنك');
    await userEvent.type(dialog.getByLabelText('ملاحظة'), 'إيداع اليوم');
    await userEvent.click(dialog.getByRole('button', { name: 'حفظ' }));
    expect(await dialog.findByRole('alert')).toHaveTextContent('لا يوجد هذا المبلغ في الدرج.');
    expect(api.sent(`POST ${PATH}/c1/movements`)[0].body).toEqual({ type: 'CashOut', amount: '9000', reasonCategory: 'BankDeposit', note: 'إيداع اليوم' });
  });

  // US-06-09 edge case, CS-11: a corrected note would record the cash a second time
  it('repeats a cash movement only unchanged while nobody knows whether it was recorded', async () => {
    serve(other);
    let online = false;
    api.on(`POST ${PATH}/c1/movements`, () => {
      if (!online) throw new TypeError('Failed to fetch');
      return { status: 201, body: {} };
    });
    openAs(`${PAGE}/c1`, { permissions: manager });
    await userEvent.click(await screen.findByRole('button', { name: 'Add or take cash' }));
    const dialog = within(screen.getByRole('dialog'));
    await userEvent.type(dialog.getByLabelText(/^Amount/), '200');
    await userEvent.type(dialog.getByLabelText('Note'), 'Change coins');
    await userEvent.click(dialog.getByRole('button', { name: 'Save' }));
    expect(await dialog.findByText(/It is not known whether it was recorded/)).toBeInTheDocument();
    expect(dialog.getByLabelText('Note')).toBeDisabled();
    online = true;
    await userEvent.click(dialog.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('The cash movement was recorded.')).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${PATH}/c1/movements`);
    expect(second.body).toEqual(first.body);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
  });

  it('records two equal cash movements as two', async () => {
    serve(other);
    api.on(`POST ${PATH}/c1/movements`, () => ({ status: 201, body: {} }));
    openAs(`${PAGE}/c1`, { permissions: manager });
    for (let i = 1; i <= 2; i++) {
      await userEvent.click(await screen.findByRole('button', { name: 'Add or take cash' }));
      const dialog = within(screen.getByRole('dialog'));
      await userEvent.type(dialog.getByLabelText(/^Amount/), '100');
      await userEvent.type(dialog.getByLabelText('Note'), 'Change coins');
      await userEvent.click(dialog.getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    }
    const keys = api.sent(`POST ${PATH}/c1/movements`).map((s) => s.headers.get('Idempotency-Key'));
    expect(keys).toHaveLength(2);
    expect(keys[1]).not.toBe(keys[0]); // with the same key the server would only repeat the first answer
  });

  describe('and a cash movement whose answer was lost, after the page was loaded again', () => {
    const MOVEMENTS = `${PATH}/c1/movements`;
    let answer: null | 'lost' | { status: number; code: string };
    beforeEach(async () => {
      serve(other);
      answer = 'lost';
      api.on(`POST ${MOVEMENTS}`, () => {
        if (answer === 'lost') throw new TypeError('Failed to fetch');
        return answer ? { status: answer.status, body: { code: answer.code } } : { status: 201, body: {} };
      });
      const app = openAs(`${PAGE}/c1`, { permissions: manager });
      await userEvent.click(await screen.findByRole('button', { name: 'Add or take cash' }));
      await fill('200', 'Change coins');
      await inDialog().findByText(/It is not known whether it was recorded/);
      app.unmount();
    });
    const inDialog = () => within(screen.getByRole('dialog'));
    const fill = async (amount: string, note: string) => {
      await userEvent.type(inDialog().getByLabelText(/^Amount/), amount);
      await userEvent.type(inDialog().getByLabelText('Note'), note);
      await userEvent.click(inDialog().getByRole('button', { name: 'Save' }));
    };
    const reload = (user: Parameters<typeof openAs>[1] = {}) => {
      useSession.setState({ status: 'unknown', accessToken: null, me: null }); // only what the browser stored is left
      return openAs(`${PAGE}/c1`, { permissions: manager, ...user });
    };
    const sent = () => api.sent(`POST ${MOVEMENTS}`);
    const keys = () => sent().map((r) => r.headers.get('Idempotency-Key'));

    // CS-11
    it('is shown at once and only repeated with the same key', async () => {
      const app = reload();
      expect(await screen.findByText(/It is not known whether it was recorded/)).toBeInTheDocument();
      expect(inDialog().getByLabelText('Note')).toHaveValue('Change coins');
      expect(inDialog().getByLabelText('Note')).toBeDisabled();
      answer = null;
      await userEvent.click(inDialog().getByRole('button', { name: 'Save' }));
      expect(await screen.findByText('The cash movement was recorded.')).toBeInTheDocument();
      expect(sent()[1].body).toEqual(sent()[0].body);
      expect(keys()[1]).toBe(keys()[0]);
      app.unmount();
      reload();
      await screen.findByRole('button', { name: 'Add or take cash' });
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument(); // forgotten after the success
    });

    it('can be changed after a refusal, with a new key', async () => {
      reload();
      await screen.findByText(/It is not known whether it was recorded/);
      answer = { status: 422, code: 'SALES.CASH_OUT_EXCEEDS_AVAILABLE' };
      await userEvent.click(inDialog().getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(inDialog().getByLabelText('Note')).toBeEnabled());
      answer = null;
      await userEvent.type(inDialog().getByLabelText('Note'), ' again');
      await userEvent.click(inDialog().getByRole('button', { name: 'Save' }));
      await screen.findByText('The cash movement was recorded.');
      expect(keys()[1]).toBe(keys()[0]);
      expect(keys()[2]).not.toBe(keys()[0]);
      expect(sent()[2].body).toMatchObject({ note: 'Change coins again' });
    });

    it('is not shown to another user', async () => {
      reload({ userId: 'u2' });
      await screen.findByRole('button', { name: 'Add or take cash' });
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });

    it('is given up only after a question, and is not sent after a day', async () => {
      const app = reload();
      await screen.findByText(/It is not known whether it was recorded/);
      await userEvent.click(inDialog().getByRole('button', { name: 'Give up this movement' }));
      expect(inDialog().getByText(/may have been recorded/)).toBeInTheDocument();
      await userEvent.click(inDialog().getByRole('button', { name: 'Cancel' }));
      expect(inDialog().getByLabelText('Note')).toHaveValue('Change coins');
      app.unmount();
      const now = Date.now();
      vi.spyOn(Date, 'now').mockReturnValue(now + 24 * 3_600_000);
      reload();
      expect(await screen.findByText(/too old to check here/)).toBeInTheDocument();
      expect(inDialog().queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
      await userEvent.click(inDialog().getByRole('button', { name: 'Give up this movement' }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
      await userEvent.click(screen.getByRole('button', { name: 'Add or take cash' }));
      expect(inDialog().getByLabelText('Note')).toHaveValue('');
      expect(sent()).toHaveLength(1);
      vi.restoreAllMocks();
    });

    it('is not replaced by a movement that was typed before it was known here', async () => {
      const [stored] = Object.entries(localStorage).filter(([k]) => k.startsWith('pms-unconfirmed:'));
      localStorage.clear();
      reload();
      await userEvent.click(await screen.findByRole('button', { name: 'Add or take cash' }));
      localStorage.setItem(...(stored as [string, string])); // sent by another window
      answer = null;
      await fill('75', 'Something else');
      await waitFor(() => expect(inDialog().getByLabelText('Note')).toHaveValue('Change coins'));
      expect(sent()).toHaveLength(1);
      await userEvent.click(inDialog().getByRole('button', { name: 'Save' }));
      await screen.findByText('The cash movement was recorded.');
      expect(keys()[1]).toBe(keys()[0]);
    });
  });

  it('is closed for the cashier only with a reason', async () => {
    serve(other);
    api.on(`POST ${PATH}/c1/force-close`, () => ({ body: closed }));
    openAs(`${PAGE}/c1/close`, { permissions: manager });
    await screen.findByRole('heading', { name: 'Close the session of علي حسن' });
    await userEvent.type(screen.getByLabelText(/^Total of the counted cash/), '1826.03');
    await userEvent.click(screen.getByRole('button', { name: 'Close it for the cashier' }));
    expect(await screen.findByText('Give a reason of 10 to 250 characters.')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Reason for closing it for the cashier'), 'Left at the end of the shift');
    await userEvent.click(screen.getByRole('button', { name: 'Close it for the cashier' }));
    await waitFor(() => expect(api.sent(`POST ${PATH}/c1/force-close`)[0].body).toMatchObject({ countedCash: '1826.03', reason: 'Left at the end of the shift' }));
  });

  it('is listed for managers with filters and the difference in words', async () => {
    api.on(`GET ${PATH}/current`, () => ({ status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    api.on(`GET ${PATH}`, () => ({ body: { items: [closed], page: 1, pageSize: 25, totalCount: 1 } }));
    openAs(PAGE, { permissions: manager });
    expect(await screen.findByText(/2\.03 missing/)).toBeInTheDocument();
    const column = screen.getAllByRole('columnheader').findIndex((h) => h.textContent === 'Refused counts');
    expect(within(screen.getByRole('row', { name: /2\.03 missing/ })).getAllByRole('cell')[column]).toHaveTextContent(/^2$/); // US-06-10-AC8
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Open');
    await waitFor(() => expect(api.sent(`GET ${PATH}`).at(-1)?.url.search).toBe('?status=Open'));
  });
});
