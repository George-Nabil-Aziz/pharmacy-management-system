import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { useSession } from '../../auth/session';
import { api, openAs, stubApi } from '../../test/app';
import { refundsOf, splitOverCards, type InspectionItem, type Returnable, type ReturnQuote, type SalesReturn } from './returns';

stubApi();

const RETURNS = '/branches/b1/sales-returns';
const SALE = '/branches/b1/sales/s1';
const cashier = ['sales.pos.sell', 'sales.sales.read', 'sales.returns.create'];
const manager = [...cashier, 'sales.returns.approve'];
const pharmacist = [...cashier, 'sales.returns.inspect'];
const HASH = 'ab'.repeat(32);

const names = { medicineNameEn: 'Panadol', medicineNameAr: 'بنادول', isControlled: false, baseUnitNameEn: 'tablet', baseUnitNameAr: 'قرص' };
const returnable: Returnable = {
  invoiceNumber: 'CAI01-INV-2026-000123', returnableUntil: '2027-01-07', outOfWindow: false,
  lines: [{ ...names, saleLineId: 'l1', batches: [{ allocationId: 'a1', batchNumber: 'B1', expiryDate: '2027-01-31', quantityBaseUnits: 12, returnableQuantityBaseUnits: 12 }, { allocationId: 'a2', batchNumber: 'B2', expiryDate: '2027-04-30', quantityBaseUnits: 8, returnableQuantityBaseUnits: 0 }] }],
};
const done: SalesReturn = {
  id: 'r1', returnNumber: 'CAI01-RET-2026-000004', status: 'Completed', saleId: 's1', invoiceNumber: 'CAI01-INV-2026-000123', businessDate: '2026-12-24', createdByName: 'منى عادل', refundTotal: 50, reason: 'Changed mind', outOfWindow: false, overrideReason: null,
  taxRefundTotal: 0, createdAt: '2026-12-24T10:00:00Z', createdByUserId: 'u2', completedAt: '2026-12-24T10:00:00Z', rejection: null,
  lines: [{ ...names, id: 'n1', batchNumber: 'B1', expiryDate: '2027-01-31', quantityBaseUnits: 5, refundAmount: 50, disposition: 'PendingInspection', dispositionNote: null }],
  refunds: [{ id: 'f1', method: 'Cash', amount: 50, terminalReference: null }], prints: [],
};
const waiting: SalesReturn = { ...done, returnNumber: null, status: 'PendingApproval', completedAt: null, refunds: [] };
let quote: ReturnQuote;
let stored: SalesReturn;

beforeEach(() => {
  localStorage.clear();
  vi.stubGlobal('print', vi.fn());
  quote = { refundTotal: 50, otherReturnsTotal: 0, refunds: [{ method: 'Cash', amount: 50, cardLast4: null }], refundableCards: [], approvalReasons: [], requiredOverride: null };
  stored = done;
  api.on('GET /branches/b1/cash-sessions/current', () => ({ body: { id: 'c1', userId: 'u1', userName: 'منى', status: 'Open', openedAt: '2026-12-24T08:00:00Z', openingBusinessDate: '2026-12-24', openingFloat: 0 } }));
  api.on(`GET ${SALE}/returnable`, () => ({ body: returnable }));
  api.on(`POST ${SALE}/return-quote`, () => ({ body: quote }));
  api.on(`POST ${RETURNS}`, () => ({ status: 201, body: stored }));
  api.on(`GET ${RETURNS}/r1`, () => ({ body: stored }));
  api.on('POST /branches/b1/auth/override', () => ({ body: { managerOverrideId: 'o1', expiresAt: '2030-01-01T00:00:00Z', overridingUser: { fullName: 'Manager' } } }));
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const created = () => api.sent(`POST ${RETURNS}`).map((r) => r.body as Record<string, unknown>);
const start = async (permissions = cashier) => {
  openAs('/b/b1/sales/s1/return', { permissions });
  await userEvent.type(await screen.findByLabelText('Units of Panadol, batch B1'), '5');
  await waitFor(() => expect(screen.getByLabelText('Reason of the return')).toBeInTheDocument());
};
const approve = async () => {
  await userEvent.type(dialog().getByLabelText("Approver's e-mail"), 'boss@example.eg');
  await userEvent.type(dialog().getByLabelText("Approver's password"), 'secret-1');
  await userEvent.click(dialog().getByRole('button', { name: 'Approve' }));
};

describe('a new return', () => {
  // US-06-21-AC1, AC2
  it('refunds what the server calculated for the chosen units', async () => {
    await start();
    expect(screen.getByLabelText('Units of Panadol, batch B2')).toBeDisabled();
    expect(await screen.findByText('EGP 50.00')).toBeInTheDocument();
    await waitFor(() => expect(button('Complete the return')).toBeEnabled());
    await userEvent.click(button('Complete the return'));
    expect(created()).toHaveLength(0); // the reason is missing
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await userEvent.click(button('Complete the return'));
    expect(await screen.findByText('The return is completed.')).toBeInTheDocument();
    expect(created()).toEqual([{ saleId: 's1', cashSessionId: 'c1', lines: [{ saleLineId: 'l1', allocationId: 'a1', quantityBaseUnits: 5 }], reason: 'Changed mind', overrideReason: null, refunds: [{ method: 'Cash', amount: '50.00' }], approvalOverrideId: null, refundMethodOverrideId: null }]);
  });

  it('accepts no more than can be returned', async () => {
    openAs('/b/b1/sales/s1/return', { permissions: cashier });
    await userEvent.type(await screen.findByLabelText('Units of Panadol, batch B1'), '13');
    expect(screen.getByText('More than can be returned.')).toBeInTheDocument();
  });

  // US-06-22-AC1, AC2, AC5, US-06-21-AC5
  it('of a late sale needs a reason and a manager, now or later', async () => {
    quote = { ...quote, approvalReasons: ['OutsideWindow'], requiredOverride: { permission: 'sales.returns.approve', contextType: 'ReturnApproval', contextHash: HASH } };
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await userEvent.type(await screen.findByLabelText('Why the late return is accepted'), 'Was in hospital');
    expect(screen.getByText('the time to return the sale has passed')).toBeInTheDocument();
    await userEvent.click(button('A manager approves now'));
    await approve();
    await waitFor(() => expect(created()).toHaveLength(1));
    expect(created()[0]).toMatchObject({ overrideReason: 'Was in hospital', approvalOverrideId: 'o1' });
    expect(api.sent('POST /branches/b1/auth/override')[0].body).toMatchObject({ contextType: 'ReturnApproval', contextHash: HASH });
  });

  // US-06-22-AC8
  it('says that the other returns of the sale count for the limit', async () => {
    quote = { ...quote, otherReturnsTotal: 960, approvalReasons: ['AmountAboveThreshold'], requiredOverride: { permission: 'sales.returns.approve', contextType: 'ReturnApproval', contextHash: HASH } };
    await start();
    expect(await screen.findByText('together with the EGP 960.00 of the other returns of this sale, the refund is above the limit')).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await waitFor(() => expect(button('A manager approves now')).toBeEnabled());
    await userEvent.click(button('A manager approves now'));
    expect(await screen.findByRole('dialog')).toHaveTextContent('Other returns of this sale already refund EGP 960.00.');
  });

  // US-06-22-AC2: without a cash session it can still be sent to the manager
  it('waits for a manager when nobody approves it here', async () => {
    stored = waiting;
    api.on('GET /branches/b1/cash-sessions/current', () => ({ status: 404, body: { code: 'COMMON.NOT_FOUND' } }));
    quote = { ...quote, approvalReasons: ['ControlledMedicine'], requiredOverride: { permission: 'sales.returns.approve', contextType: 'ReturnApproval', contextHash: HASH } };
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    expect(await screen.findByText('You need an open cash session to pay a refund.')).toBeInTheDocument();
    await waitFor(() => expect(button('Send for approval')).toBeEnabled());
    await userEvent.click(button('Send for approval'));
    expect(await screen.findByText(/waiting for a manager. Nothing was refunded yet/)).toBeInTheDocument();
    expect(created()[0]).toMatchObject({ cashSessionId: null, refunds: null, approvalOverrideId: null });
  });

  // US-06-23-AC1, AC4
  it('asks a manager when more goes to a method than was paid with it', async () => {
    api.on(`POST ${RETURNS}`, ({ body }) =>
      (body as { refundMethodOverrideId: string | null }).refundMethodOverrideId
        ? { status: 201, body: done }
        : { status: 422, body: { code: 'SALES.REFUND_METHOD_NOT_ALLOWED', requiredOverride: { permission: 'sales.returns.approve', contextType: 'RefundMethod', contextHash: HASH } } },
    );
    quote = { ...quote, refunds: [{ method: 'Card', amount: 50, cardLast4: '4242' }] };
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    expect(screen.getByLabelText('Reference of the card refund')).toBeInTheDocument();
    await userEvent.clear(screen.getByLabelText('Refund in cash (EGP)'));
    await userEvent.type(screen.getByLabelText('Refund in cash (EGP)'), '50');
    await userEvent.click(button('Complete the return'));
    await screen.findByRole('dialog');
    await approve();
    await waitFor(() => expect(created()).toHaveLength(2));
    expect(created()[1]).toMatchObject({ refunds: [{ method: 'Cash', amount: '50.00' }], refundMethodOverrideId: 'o1' });
  });

  // US-06-23-AC3
  it('asks for the reference of the terminal instead of doing nothing', async () => {
    quote = { ...quote, refunds: [{ method: 'Card', amount: 50, cardLast4: '4242' }] };
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await waitFor(() => expect(button('Complete the return')).toBeEnabled());
    await userEvent.click(button('Complete the return'));
    expect(await screen.findByText('Enter the reference from the card terminal.')).toBeInTheDocument();
    expect(created()).toHaveLength(0);
  });

  // FR-06-050, US-06-23-AC3: a terminal gives back at most what the card paid
  it('is refunded to each card that paid, with a reference for each', async () => {
    quote = { ...quote, refunds: [{ method: 'Cash', amount: 10, cardLast4: null }, { method: 'Card', amount: 30, cardLast4: '1111' }, { method: 'Card', amount: 10, cardLast4: '2222' }], refundableCards: [{ amount: 30, cardLast4: '1111' }, { amount: 70, cardLast4: '2222' }] };
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    expect(screen.getByLabelText(/refund of EGP.10\.00 to card 2 \(ends in 2222\)/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(/refund of EGP.30\.00 to card 1 \(ends in 1111\)/), 'BACK0001');
    await waitFor(() => expect(button('Complete the return')).toBeEnabled());
    await userEvent.click(button('Complete the return'));
    expect(await screen.findByText('Enter the reference from the card terminal.')).toBeInTheDocument();
    expect(created()).toHaveLength(0);
    // Less in cash: the second card has more left.
    await userEvent.clear(screen.getByLabelText('Refund in cash (EGP)'));
    await userEvent.type(screen.getByLabelText(/refund of EGP.20\.00 to card 2/), 'BACK0002');
    await userEvent.click(button('Complete the return'));
    await screen.findByText('The return is completed.');
    expect(created()[0]).toMatchObject({ refunds: [{ method: 'Card', amount: '30.00', terminalReference: 'BACK0001' }, { method: 'Card', amount: '20.00', terminalReference: 'BACK0002' }] });
  });

  // FR-06-021
  it('says so when the cash session cannot be read', async () => {
    api.on('GET /branches/b1/cash-sessions/current', () => ({ status: 500, body: { code: 'COMMON.INTERNAL_ERROR' } }));
    await start();
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });

  // CS-11, US-06-21-AC4: a second return of the same items would refund them twice
  it('is only repeated unchanged while nobody knows whether it was recorded', async () => {
    const recorded = new Map<string, unknown>();
    let online = false;
    api.on(`POST ${RETURNS}`, ({ headers, body }) => {
      recorded.set(headers.get('Idempotency-Key')!, body);
      if (!online) throw new TypeError('Failed to fetch');
      return { status: 201, body: done };
    });
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await waitFor(() => expect(button('Complete the return')).toBeEnabled());
    await userEvent.click(button('Complete the return'));
    expect(await screen.findByText('It is not known whether the return was recorded')).toBeInTheDocument();
    expect(screen.queryByLabelText('Reason of the return')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Units of Panadol, batch B1')).not.toBeInTheDocument();
    online = true;
    await userEvent.click(button('Check again and complete'));
    expect(await screen.findByText('The return is completed.')).toBeInTheDocument();
    expect(created()).toHaveLength(2);
    expect(created()[1]).toEqual(created()[0]);
    expect(recorded.size).toBe(1);
  });

  describe('whose answer was lost, after the page was loaded again', () => {
    const UNKNOWN = 'It is not known whether the return was recorded';
    /** The returns the server recorded, by Idempotency-Key. */
    let recorded: Map<string, unknown>;
    let answer: null | 'lost' | { status: number; code: string };
    beforeEach(() => {
      recorded = new Map();
      answer = 'lost';
      api.on(`POST ${RETURNS}`, ({ headers, body }) => {
        if (typeof answer === 'object' && answer) return { status: answer.status, body: { code: answer.code } };
        recorded.set(headers.get('Idempotency-Key')!, body);
        if (answer === 'lost') throw new TypeError('Failed to fetch');
        return { status: 201, body: done };
      });
    });
    const keys = () => api.sent(`POST ${RETURNS}`).map((r) => r.headers.get('Idempotency-Key'));
    const complete = async (reason = 'Changed mind') => {
      await userEvent.type(screen.getByLabelText('Reason of the return'), reason);
      await waitFor(() => expect(button('Complete the return')).toBeEnabled());
      await userEvent.click(button('Complete the return'));
    };
    const lose = async () => {
      const app = openAs('/b/b1/sales/s1/return', { permissions: cashier });
      await userEvent.type(await screen.findByLabelText('Units of Panadol, batch B1'), '5');
      await screen.findByLabelText('Reason of the return');
      await complete();
      await screen.findByText(UNKNOWN);
      app.unmount();
    };
    const reload = (user: Parameters<typeof openAs>[1] = {}, branch = 'b1') => {
      useSession.setState({ status: 'unknown', accessToken: null, me: null }); // only what the browser stored is left
      return openAs(`/b/${branch}/sales/s1/return`, { permissions: cashier, ...user });
    };

    // CS-11, US-06-21-AC4
    it('is only repeated with the same key, also when everything of the sale is returned by now', async () => {
      await lose();
      api.on(`GET ${SALE}/returnable`, () => ({ status: 409, body: { code: 'SALES.SALE_NOT_RETURNABLE' } }));
      const app = reload();
      expect(await screen.findByText(UNKNOWN)).toBeInTheDocument();
      expect(screen.queryByLabelText('Units of Panadol, batch B1')).not.toBeInTheDocument();
      answer = null;
      await userEvent.click(button('Check again and complete'));
      expect(await screen.findByText('The return is completed.')).toBeInTheDocument();
      expect(created()[1]).toEqual(created()[0]);
      expect(recorded.size).toBe(1);
      app.unmount();
      api.on(`GET ${SALE}/returnable`, () => ({ body: returnable }));
      reload();
      expect(await screen.findByLabelText('Units of Panadol, batch B1')).toBeInTheDocument(); // forgotten after the success
    });

    it('starts again after a refusal, and another return has another key', async () => {
      await lose();
      reload();
      await screen.findByText(UNKNOWN);
      answer = { status: 422, code: 'SALES.CASH_SESSION_NOT_OPEN' };
      await userEvent.click(button('Check again and complete'));
      expect(await screen.findByText('The cash session is closed. Reload the page.')).toBeInTheDocument();
      answer = null;
      await userEvent.type(await screen.findByLabelText('Units of Panadol, batch B1'), '5');
      await screen.findByLabelText('Reason of the return');
      await complete('Wrong size');
      expect(await screen.findByText('The return is completed.')).toBeInTheDocument();
      expect(keys()[1]).toBe(keys()[0]);
      expect(keys()[2]).not.toBe(keys()[0]);
    });

    it('is not shown to another user or in another branch', async () => {
      await lose();
      const app = reload({ userId: 'u2' });
      expect(await screen.findByLabelText('Units of Panadol, batch B1')).toBeInTheDocument();
      app.unmount();
      api.on('GET /branches/b2/sales/s1/returnable', () => ({ body: returnable }));
      reload({ branches: ['b1', 'b2'].map((id) => ({ id, code: id, name: id, timeZone: 'Africa/Cairo', isDefault: id === 'b1' })) }, 'b2');
      expect(await screen.findByLabelText('Units of Panadol, batch B1')).toBeInTheDocument();
    });

    it('is not sent after a day, when the server has forgotten the key, and can be given up', async () => {
      await lose();
      const now = Date.now();
      vi.spyOn(Date, 'now').mockReturnValue(now + 24 * 3_600_000);
      reload();
      expect(await screen.findByText(/too old to check here/)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Check again and complete' })).not.toBeInTheDocument();
      await userEvent.click(button('Give up this return'));
      await userEvent.click(dialog().getByRole('button', { name: 'Give up this return' }));
      expect(await screen.findByLabelText('Units of Panadol, batch B1')).toBeInTheDocument();
      expect(created()).toHaveLength(1);
      vi.restoreAllMocks();
    });

    it('is not replaced by a return that another window sends', async () => {
      const app = openAs('/b/b1/sales/s1/return', { permissions: cashier });
      await userEvent.type(await screen.findByLabelText('Units of Panadol, batch B1'), '3');
      await screen.findByLabelText('Reason of the return');
      const other = { key: '00000000-0000-4000-8000-000000000001', body: { saleId: 's1', reason: 'Of the other window' }, sentAt: new Date().toISOString() };
      localStorage.setItem('pms-unconfirmed:return:u1:b1:s1', JSON.stringify(other));
      await complete();
      expect(await screen.findByText(UNKNOWN)).toBeInTheDocument();
      expect(created()).toHaveLength(0);
      answer = null;
      await userEvent.click(button('Check again and complete'));
      await screen.findByText('The return is completed.');
      expect(created()).toEqual([other.body]);
      expect(keys()).toEqual([other.key]);
      app.unmount();
    });
  });

  // US-06-21-AC4, CS-05
  it('shows what is left when a colleague returned the same items meanwhile', async () => {
    api.on(`POST ${RETURNS}`, () => ({ status: 422, body: { code: 'SALES.RETURN_QUANTITY_EXCEEDED', saleLineId: 'l1', returnableQuantityBaseUnits: 2 } }));
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await waitFor(() => expect(button('Complete the return')).toBeEnabled());
    const [line] = returnable.lines;
    api.on(`GET ${SALE}/returnable`, () => ({ body: { ...returnable, lines: [{ ...line, batches: [{ ...line.batches[0], returnableQuantityBaseUnits: 2 }, line.batches[1]] }] } }));
    await userEvent.click(button('Complete the return'));
    expect(await screen.findByText('More than can be returned.')).toBeInTheDocument();
  });

  // US-06-22-AC1: the approval covers the refund total, which another return can change by a piaster
  it('asks for the approval of the present refund after a refused one', async () => {
    const NEWER = 'cd'.repeat(32);
    const required = (contextHash: string) => ({ ...quote, approvalReasons: ['ControlledMedicine' as const], requiredOverride: { permission: 'sales.returns.approve', contextType: 'ReturnApproval', contextHash } });
    quote = required(HASH);
    api.on(`POST ${RETURNS}`, () => ({ status: 422, body: { code: 'SALES.OVERRIDE_INVALID' } }));
    await start();
    await userEvent.type(screen.getByLabelText('Reason of the return'), 'Changed mind');
    await waitFor(() => expect(button('A manager approves now')).toBeEnabled());
    await userEvent.click(button('A manager approves now'));
    quote = required(NEWER);
    await approve();
    await waitFor(() => expect(created()).toHaveLength(1));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(button('A manager approves now')).toBeEnabled());
    await userEvent.click(button('A manager approves now'));
    await approve();
    await waitFor(() => expect(api.sent('POST /branches/b1/auth/override')).toHaveLength(2));
    expect(api.sent('POST /branches/b1/auth/override')[1].body).toMatchObject({ contextHash: NEWER });
  });

  it('divides a refund between cash and card', () => {
    const card = (amount: number) => ({ amount, cardLast4: null });
    expect(refundsOf(5000, { cash: '20', references: ['REF1'] }, [card(100)])).toEqual([{ method: 'Cash', amount: '20.00' }, { method: 'Card', amount: '30.00', terminalReference: 'REF1' }]);
    expect(refundsOf(5000, { cash: '20', references: [] }, [card(100)])).toBeNull();
    expect(refundsOf(5000, { cash: '60', references: [] }, [card(100)])).toBeNull();
    expect(refundsOf(0, { cash: '', references: [] }, [])).toEqual([]);
  });

  it('divides the part on cards by what is left of each', () => {
    const cards = [0, 10.1, 20].map((amount) => ({ amount, cardLast4: null }));
    expect(splitOverCards(3010, cards)).toEqual([{ index: 1, amount: 1010, cardLast4: null }, { index: 2, amount: 2000, cardLast4: null }]);
    expect(splitOverCards(1000, cards)).toEqual([{ index: 1, amount: 1000, cardLast4: null }]);
    // More than was paid by card needs a manager; it goes to the last card, or to any card of a sale paid in cash.
    expect(splitOverCards(4000, cards).map((c) => c.amount)).toEqual([1010, 2990]);
    expect(splitOverCards(500, [])).toEqual([{ index: 0, amount: 500, cardLast4: null }]);
    expect(splitOverCards(0, cards)).toEqual([]);
  });
});

describe('a stored return', () => {
  // US-06-22-AC3, AC4
  it('is approved from the drawer of the manager or rejected with a reason', async () => {
    stored = waiting;
    api.on(`POST ${RETURNS}/r1/approve`, () => ({ body: (stored = done) }));
    openAs('/b/b1/returns/r1', { permissions: manager });
    await userEvent.click(await screen.findByRole('button', { name: 'Reject the return' }));
    await userEvent.type(dialog().getByLabelText('Reason'), 'opened');
    await userEvent.click(dialog().getByRole('button', { name: 'Reject the return' }));
    expect(api.sent(`POST ${RETURNS}/r1/reject`)).toHaveLength(0);
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel' }));
    await userEvent.click(button('Approve and refund'));
    await waitFor(() => expect(dialog().getByLabelText('Refund in cash (EGP)')).toHaveValue('50.00'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and refund' }));
    expect(await screen.findByText('The return is completed.')).toBeInTheDocument();
    expect(api.sent(`POST ${RETURNS}/r1/approve`)[0].body).toEqual({ cashSessionId: 'c1', refunds: [{ method: 'Cash', amount: '50.00' }] });
    expect(await screen.findByRole('heading', { name: 'CAI01-RET-2026-000004' })).toBeInTheDocument();
  });

  // US-06-22 edge case
  it('shows the decision of a colleague who was faster', async () => {
    stored = waiting;
    api.on(`POST ${RETURNS}/r1/approve`, () => {
      stored = done;
      return { status: 409, body: { code: 'SALES.RETURN_NOT_PENDING' } };
    });
    openAs('/b/b1/returns/r1', { permissions: manager });
    await userEvent.click(await screen.findByRole('button', { name: 'Approve and refund' }));
    await waitFor(() => expect(dialog().getByLabelText('Refund in cash (EGP)')).toHaveValue('50.00'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and refund' }));
    expect(await dialog().findByRole('alert')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('heading', { name: 'CAI01-RET-2026-000004' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reject the return' })).not.toBeInTheDocument();
  });

  // FR-06-050, US-06-23-AC1
  it('proposes to the manager the card that the sale was paid with', async () => {
    stored = { ...waiting, suggestedRefunds: [{ method: 'Cash', amount: 10, cardLast4: null }, { method: 'Card', amount: 40, cardLast4: '4242' }], refundableCards: [{ amount: 90, cardLast4: '4242' }], otherReturnsTotal: 980 };
    api.on(`POST ${RETURNS}/r1/approve`, () => ({ body: (stored = done) }));
    openAs('/b/b1/returns/r1', { permissions: manager });
    await userEvent.click(await screen.findByRole('button', { name: 'Approve and refund' }));
    expect(screen.getByText('Other returns of this sale').nextSibling).toHaveTextContent('EGP 980.00'); // FR-06-049: why 50.00 waits
    await waitFor(() => expect(dialog().getByLabelText('Refund in cash (EGP)')).toHaveValue('10.00'));
    await userEvent.type(dialog().getByLabelText(/reference/i), 'REF12345');
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and refund' }));
    expect(await screen.findByText('The return is completed.')).toBeInTheDocument();
    expect(api.sent(`POST ${RETURNS}/r1/approve`)[0].body).toMatchObject({ refunds: [{ method: 'Cash', amount: '10.00' }, { method: 'Card', amount: '40.00', terminalReference: 'REF12345' }] });
  });

  // US-06-22-AC6 (BR-06-022): never by the person who asked for it
  it('offers no decision to its creator', async () => {
    stored = { ...waiting, createdByUserId: 'u1' };
    openAs('/b/b1/returns/r1', { permissions: manager });
    expect(await screen.findByText('Waiting for approval')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve and refund' })).not.toBeInTheDocument();
  });

  it('is printed in the language of the receipt', async () => {
    api.on(`POST ${RETURNS}/r1/prints`, () => ({
      status: 201,
      body: {
        copyNumber: 0, isCopy: false, printedAt: '2026-12-24T10:00:01Z', format: 'Thermal80mm', language: 'ar', timeZone: 'Africa/Cairo', footer: 'شكرًا', return: done,
        seller: { nameAr: 'صيدلية النور', nameEn: null, legalName: null, taxRegistrationNumber: null, commercialRegistrationNumber: null, branchNameAr: 'الفرع الرئيسي', branchNameEn: null, addressLine: null, city: null, phone: null },
      },
    }));
    openAs('/b/b1/returns/r1', { permissions: cashier });
    await userEvent.click(await screen.findByRole('button', { name: 'Print the receipt' }));
    const paper = await screen.findByRole('article', { name: 'إيصال مرتجع', hidden: true });
    await waitFor(() => expect(print).toHaveBeenCalledOnce());
    for (const part of ['صيدلية النور', 'CAI01-RET-2026-000004', 'CAI01-INV-2026-000123', '50.00', 'نقدًا']) expect(paper).toHaveTextContent(part);
  });

  it('is found in the list by its status', async () => {
    api.on(`GET ${RETURNS}`, () => ({ body: { items: [waiting], page: 1, pageSize: 25, totalCount: 1 } }));
    openAs('/b/b1/returns', { permissions: manager });
    await userEvent.selectOptions(await screen.findByLabelText('Status'), 'PendingApproval');
    await waitFor(() => expect(api.sent(`GET ${RETURNS}`).at(-1)!.url.searchParams.get('status')).toBe('PendingApproval'));
    expect(await screen.findByRole('link', { name: 'No number yet' })).toHaveAttribute('href', '/b/b1/returns/r1');
  });
});

describe('inspection', () => {
  const item: InspectionItem = { ...names, returnId: 'r1', lineId: 'n1', returnNumber: 'CAI01-RET-2026-000004', returnDate: '2026-12-10', batchNumber: 'B1', expiryDate: '2027-01-31', quantityBaseUnits: 5, ageDays: 14, isOverdue: true };
  const URL = `POST ${RETURNS}/r1/lines/n1/disposition`;

  // US-06-24-AC1, AC2, AC4
  it('puts an item back or discards it, and shows why a batch cannot take it', async () => {
    let queue = [item];
    api.on(`GET ${RETURNS}/inspection-queue`, () => ({ body: { items: queue, page: 1, pageSize: 25, totalCount: queue.length } }));
    api.on(URL, ({ body }) => {
      if ((body as { disposition: string }).disposition === 'Restocked') return { status: 422, body: { code: 'SALES.RESTOCK_NOT_ALLOWED', reason: 'Expired' } };
      queue = [];
      return { body: done };
    });
    openAs('/b/b1/returns/inspection', { permissions: pharmacist });
    expect(await screen.findByText('Waiting for 14 days')).toBeInTheDocument();
    await userEvent.click(button('Put Panadol back on the shelf'));
    await userEvent.click(dialog().getByRole('button', { name: 'Back on the shelf' }));
    expect(await dialog().findByRole('alert')).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel' }));
    await userEvent.click(button('Discard Panadol'));
    await userEvent.type(dialog().getByLabelText('Note (optional)'), 'Box damaged');
    await userEvent.click(dialog().getByRole('button', { name: 'Discard' }));
    expect(await screen.findByText('No returned items wait for an inspection.')).toBeInTheDocument();
    expect(api.sent(URL).map((r) => r.body)).toEqual([{ disposition: 'Restocked', note: null }, { disposition: 'Discarded', note: 'Box damaged' }]);
  });

  it('is in Arabic from right to left', async () => {
    api.on(`GET ${RETURNS}/inspection-queue`, () => ({ body: { items: [item], page: 1, pageSize: 25, totalCount: 1 } }));
    openAs('/b/b1/returns/inspection', { permissions: pharmacist }, 'ar');
    expect(await screen.findByText('ينتظر منذ 14 يومًا')).toBeInTheDocument();
    expect(document.documentElement.dir).toBe('rtl');
  });

  it('names the medicine in the dialog as the list does', async () => {
    api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'MedicineNameDisplay', value: 'UiLanguagePrimary' }] } }));
    api.on(`GET ${RETURNS}/inspection-queue`, () => ({ body: { items: [item], page: 1, pageSize: 25, totalCount: 1 } }));
    openAs('/b/b1/returns/inspection', { permissions: pharmacist }, 'ar');
    await userEvent.click((await screen.findAllByRole('button', { name: /بنادول/ }))[0]);
    expect(dialog().getByText('بنادول')).toBeInTheDocument();
  });
});
