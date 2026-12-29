import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import { momentIn, type Stocktake, type StocktakeLine } from './stocktakes';

stubApi();

const API = '/branches/b1/inventory/stocktakes';
const PAGE = '/b/b1/inventory/stocktakes';
const counter = { permissions: ['inventory.stocktakes.manage', 'inventory.batches.read', 'catalog.medicines.read'] };
const manager = { permissions: [...counter.permissions, 'inventory.stocktakes.approve'] };
const page = <T,>(items: T[], totalCount = items.length) => ({ body: { items, page: 1, pageSize: 50, totalCount } });
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const cells = (row: HTMLElement) => [...(row as HTMLTableRowElement).cells].map((c) => c.textContent.replace(/[\u200e\u200f\u061c]/g, '').replace(/\u00a0/g, ' ').trim());
const lastQuery = (name: string) => Object.fromEntries(api.sent(name).at(-1)!.url.searchParams);
const count = (name: string) => screen.findByLabelText(`Units of ${name}`);

const panadol = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol', tradeNameAr: 'بنادول', strengthText: '500 mg', packSize: 20 };
const stocktake: Stocktake = {
  id: 't1', type: 'Cycle', number: 'CAI01-STK-2026-000001', status: 'Counting', note: null, round: 1, recountReason: null, lineCount: 2, openCount: 2, excludedCount: 0, createdAt: '2026-12-28T06:00:00Z', createdBy: 'u1',
  startedAt: '2026-12-28T06:00:00Z', startedBy: 'u1', submittedAt: null, submittedBy: null, approvedAt: null, approvedBy: null, cancelledAt: null, cancelledBy: null, cancelReason: null, needsAnotherPerson: false, medicines: [panadol], categoryIds: ['c1'],
};
const line: StocktakeLine = {
  id: 'l1', medicine: panadol, batchNumber: 'AB1', expiryDate: '2027-08-31', isFound: false, sharesLabel: false, isOpen: true, isReturned: false, countedQuantity: null, countedAt: null, countedBy: null, excludeReason: null, excludeNote: null,
};
const second: StocktakeLine = { ...line, id: 'l2', batchNumber: 'AB2', sharesLabel: true };
const show = (s: Partial<Stocktake>, lines: StocktakeLine[]) => {
  api.on(`GET ${API}/t1`, () => ({ body: { ...stocktake, ...s }, etag: '"7"' }));
  api.on(`GET ${API}/t1/lines`, () => page(lines));
};

beforeEach(() => {
  api.on('GET /catalog/categories/tree', () => ({ body: [{ id: 'c1', nameEn: 'Antibiotics', nameAr: 'مضادات حيوية', children: [{ id: 'c2', nameEn: 'Syrups', nameAr: 'شراب', children: [] }] }] }));
  api.on('GET /catalog/medicines/search', () => ({ body: { items: [{ ...panadol, dosageForm: { en: 'Tablet', ar: 'قرص' } }] } }));
});

describe('a new stocktake', () => {
  // US-04-23-AC1
  it('covers categories and medicines, or the whole branch', async () => {
    api.on(`GET ${API}`, () => page([{ ...stocktake, status: 'Draft', number: null }]));
    show({ status: 'Draft', number: null, startedAt: null }, []);
    api.on(`POST ${API}`, () => ({ status: 422, body: { code: 'INVENTORY.STOCKTAKE_SCOPE_INVALID' } }));
    openAs(PAGE, counter);
    expect(cells((await screen.findAllByRole('row'))[1]).slice(0, 3)).toEqual(['Draft of 28/12/2026', 'Draft', 'Part of the stock']);
    await userEvent.click(screen.getByRole('link', { name: 'New stocktake' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Create' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose at least one medicine or category');

    await userEvent.selectOptions(screen.getByLabelText('Add a category'), await screen.findByRole('option', { name: 'Antibiotics › Syrups' }));
    await userEvent.type(screen.getByLabelText('Add a medicine'), 'pana');
    await userEvent.click(await screen.findByRole('option', { name: /Panadol/ }));
    await userEvent.click(button('Remove Antibiotics › Syrups'));
    await userEvent.selectOptions(screen.getByLabelText('Add a category'), 'c1');
    api.on(`POST ${API}`, () => ({ status: 201, body: stocktake }));
    await userEvent.click(button('Create'));
    expect(await screen.findByRole('heading', { name: 'Draft of 28/12/2026' })).toBeInTheDocument();
    expect(api.sent(`POST ${API}`).at(-1)!.body).toEqual({ type: 'Cycle', note: null, medicineIds: ['m1'], categoryIds: ['c1'] });
    expect(screen.getByText('Antibiotics')).toBeInTheDocument();
    expect(api.sent(`GET ${API}/t1/lines`)).toEqual([]); // nothing to count before the start
  });

  // US-04-23-AC2, US-04-23-AC3
  it('starts after a question, unless another one counts the same batches', async () => {
    show({ status: 'Draft', number: null, startedAt: null }, [line]);
    api.on(`POST ${API}/t1/start`, () => ({ status: 409, body: { code: 'INVENTORY.STOCKTAKE_SCOPE_OVERLAP', batches: [] } }));
    openAs(`${PAGE}/t1`, counter);
    await userEvent.click(await screen.findByRole('button', { name: 'Start counting' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Start' }));
    expect(await dialog().findByRole('alert')).toHaveTextContent('in another stocktake');
    api.on(`POST ${API}/t1/start`, () => ({ body: stocktake, etag: '"8"' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Start' }));
    expect(await screen.findByRole('heading', { name: 'CAI01-STK-2026-000001' })).toBeInTheDocument();
    expect(await count('Panadol AB1')).toBeInTheDocument();
    expect(api.sent(`POST ${API}/t1/start`)[0].headers.get('If-Match')).toBe('"7"');
  });
});

describe('counting', () => {
  // US-04-24-AC1, US-04-24-AC2, NFR-04-010
  it('goes from line to line with the keyboard and shows nothing of the system', async () => {
    show({}, [line, second]);
    api.on(`PUT ${API}/t1/lines/l1`, () => ({ body: { ...line, countedQuantity: 47 } }));
    openAs(`${PAGE}/t1`, counter);
    const first = await count('Panadol AB1');
    expect(screen.getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Medicine', 'Batch', 'Expiry', 'Units on the shelf', 'Action']);
    expect(screen.getByText(/Another line has the same number and date/)).toBeInTheDocument();
    show({ openCount: 1 }, [{ ...line, countedQuantity: 47, countedAt: '2026-12-28T07:12:00Z' }, second]);
    await userEvent.type(first, '٤٧{Enter}');
    expect(await count('Panadol AB2')).toHaveFocus();
    expect(await screen.findByText('28/12/2026 09:12 AM')).toBeInTheDocument();
    expect(await screen.findByText('1 of 2, left out: 0')).toBeInTheDocument();
    expect(api.sent(`PUT ${API}/t1/lines/l1`)[0].body).toEqual({ countedQuantity: 47, countedAt: null });
    expect(screen.queryByRole('option', { name: 'With a difference' })).not.toBeInTheDocument();
  });

  // US-04-24-AC3
  it('refuses what is no count, and sends the time of a count on paper', async () => {
    show({}, [line]);
    api.on(`PUT ${API}/t1/lines/l1`, () => ({ status: 400, body: { code: 'COMMON.VALIDATION_FAILED', errors: { countedAt: ['INVENTORY.COUNTED_AT_INVALID'] } } }));
    openAs(`${PAGE}/t1`, counter);
    await userEvent.type(await count('Panadol AB1'), '-1{Enter}');
    expect(await screen.findByText('Enter a valid quantity.')).toBeInTheDocument();
    expect(api.sent(`PUT ${API}/t1/lines/l1`)).toEqual([]);
    await userEvent.type(screen.getByLabelText('Time of the count'), '2026-12-28T07:59');
    await userEvent.clear(await count('Panadol AB1'));
    await userEvent.type(await count('Panadol AB1'), '5');
    await userEvent.click(button('Save the count of Panadol AB1'));
    expect(await screen.findByText(/Check the time of the count/)).toBeInTheDocument();
    expect(api.sent(`PUT ${API}/t1/lines/l1`)[0].body).toEqual({ countedQuantity: 5, countedAt: '2026-12-28T05:59:00.000Z' });
  });

  // Edge case of US-04-24: a scanner finds the medicine and the units are typed at once
  it('finds a line with the scanner', async () => {
    show({}, [line, second]);
    openAs(`${PAGE}/t1`, counter);
    await userEvent.type(await screen.findByLabelText('Medicine, barcode or batch'), '6221000{Enter}');
    await waitFor(() => expect(lastQuery(`GET ${API}/t1/lines`)).toMatchObject({ search: '6221000' }));
    await waitFor(async () => expect(await count('Panadol AB1')).toHaveFocus());
  });

  // US-04-24-AC4
  it('adds a batch that is not in the list; only an approver types its cost', async () => {
    show({}, [line]);
    api.on(`POST ${API}/t1/lines`, () => ({ status: 409, body: { code: 'INVENTORY.STOCKTAKE_LINE_EXISTS' } }));
    openAs(`${PAGE}/t1`, counter);
    await userEvent.click(await screen.findByRole('button', { name: 'Add a batch' }));
    expect(dialog().queryByLabelText('Cost of one unit')).not.toBeInTheDocument();
    await userEvent.type(dialog().getByLabelText('Medicine'), 'pana');
    await userEvent.click(await dialog().findByRole('option', { name: /Panadol/ }));
    await userEvent.type(dialog().getByLabelText('Batch'), 'Z5');
    await userEvent.type(dialog().getByLabelText('Expiry'), '06/2027');
    await userEvent.type(dialog().getByLabelText('Units on the shelf'), '6');
    await userEvent.click(dialog().getByRole('button', { name: 'Add' }));
    expect(await dialog().findByText(/in the list already/)).toBeInTheDocument();
    api.on(`POST ${API}/t1/lines`, () => ({ status: 201, body: { ...line, id: 'l3' } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.sent(`POST ${API}/t1/lines`).at(-1)!.body).toEqual({ medicineId: 'm1', batchNumber: 'Z5', expiry: '06/2027', countedQuantity: 6, unitCost: null });
  });

  // US-04-24-AC5, US-04-24-AC6
  it('is finished when every line is counted or left out', async () => {
    show({}, [line]);
    api.on(`POST ${API}/t1/submit`, () => ({ status: 422, body: { code: 'INVENTORY.STOCKTAKE_INCOMPLETE', totalCount: 1, lines: [{ lineId: 'l1', medicineId: 'm1', batchNumber: 'AB1' }] } }));
    api.on(`PUT ${API}/t1/lines/l1`, () => ({ body: line }));
    openAs(`${PAGE}/t1`, counter);
    await userEvent.click(await screen.findByRole('button', { name: 'Finish the count' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Submit' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Some lines are not counted yet');
    await waitFor(() => expect(lastQuery(`GET ${API}/t1/lines`)).toMatchObject({ state: 'Open' }));

    await userEvent.click(button('Leave out Panadol AB1'));
    await userEvent.selectOptions(dialog().getByLabelText('Why'), 'Other');
    await userEvent.click(dialog().getByRole('button', { name: 'Leave out' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    await userEvent.selectOptions(dialog().getByLabelText('Why'), 'NotAccessible');
    await userEvent.click(dialog().getByRole('button', { name: 'Leave out' }));
    await waitFor(() => expect(api.sent(`PUT ${API}/t1/lines/l1`)[0]?.body).toEqual({ excludeReason: 'NotAccessible', excludeNote: null }));

    const pending = { ...stocktake, status: 'PendingApproval' as const, openCount: 0 };
    api.on(`POST ${API}/t1/submit`, () => ({ body: pending, etag: '"8"' }));
    show(pending, [{ ...line, isOpen: false, excludeReason: 'NotAccessible' }]);
    await userEvent.click(button('Finish the count'));
    await userEvent.click(dialog().getByRole('button', { name: 'Submit' }));
    expect(await screen.findByText('The count is submitted and waits for approval.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByLabelText('Units of Panadol AB1')).not.toBeInTheDocument());
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });
});

describe('the approval', () => {
  const pending: Partial<Stocktake> = { status: 'PendingApproval', openCount: 0, submittedAt: '2026-12-28T10:00:00Z', submittedBy: 'u2', totals: { lines: 1, surplus: 0, shortage: -6, withoutCost: 0 } };
  const counted: StocktakeLine = { ...line, isOpen: false, countedQuantity: 44, countedAt: '2026-12-28T07:12:00Z', batchId: 'x1', snapshotOnHand: 50, expected: 47, variance: -3, varianceValue: -6, unitCost: 2 };

  // US-04-25-AC1, US-04-25-AC2, US-04-25-AC5, US-04-25-AC3
  it('shows the differences, returns what no longer fits and corrects the stock', async () => {
    show(pending, [counted, { ...counted, id: 'l2', batchNumber: 'AB2', variance: 2, varianceValue: 4 }]);
    api.on(`POST ${API}/t1/approve`, () => ({ status: 409, body: { code: 'INVENTORY.STOCKTAKE_VARIANCE_CONFLICT', lines: [{ lineId: 'l1', medicineId: 'm1', batchNumber: 'AB1' }] } }));
    openAs(`${PAGE}/t1`, manager);
    const rows = within(await screen.findByRole('table', { name: 'Batches to count' })).getAllByRole('row');
    expect(cells(rows[1]).slice(3)).toEqual(['08/2027', '44', '47', '-3', '-EGP 6.00']);
    expect(cells(rows[2])[6]).toBe('+2');
    expect(button(/^Count again/)).toBeDisabled();
    await userEvent.click(button('Approve'));
    expect(dialog().getByText(/Lines with a difference: 1/)).toBeInTheDocument();
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and correct the stock' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('changed too much');
    expect(screen.getByLabelText('Choose Panadol AB1')).toBeChecked();

    api.on(`POST ${API}/t1/return-for-recount`, () => ({ body: { ...stocktake, round: 2, recountReason: 'Recount shelf 3 please' }, etag: '"8"' }));
    await userEvent.click(button('Count again (1)'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'Recount shelf 3 please');
    await userEvent.click(dialog().getByRole('button', { name: 'Return to the counters' }));
    expect(await screen.findByText(/have to be counted again: Recount shelf 3 please/)).toBeInTheDocument();
    expect(api.sent(`POST ${API}/t1/return-for-recount`)[0].body).toEqual({ lineIds: ['l1'], reason: 'Recount shelf 3 please' });
    await userEvent.click(button('Show these lines'));
    await waitFor(() => expect(lastQuery(`GET ${API}/t1/lines`)).toMatchObject({ state: 'Returned' }));
  });

  // US-04-25-AC2, US-04-25-AC7
  it('repeats a lost approval with the same key', async () => {
    show(pending, [counted]);
    api.on(`POST ${API}/t1/approve`, () => ({ status: 503, body: { code: 'COMMON.LOCK_TIMEOUT' } }));
    openAs(`${PAGE}/t1`, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Approve' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and correct the stock' }));
    await dialog().findByRole('alert');
    api.on(`POST ${API}/t1/approve`, () => ({ body: { ...stocktake, ...pending, status: 'Posted' }, etag: '"8"' }));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and correct the stock' }));
    expect(await screen.findByText('The stock is corrected.')).toBeInTheDocument();
    const keys = api.sent(`POST ${API}/t1/approve`).map((r) => r.headers.get('Idempotency-Key'));
    expect(keys).toHaveLength(2);
    expect(new Set(keys).size).toBe(1);
    expect(screen.queryByRole('button', { name: 'Cancel the stocktake' })).not.toBeInTheDocument();
  });

  // US-04-25-AC4, US-04-25-AC6
  it('is not for the person who counted, and needs the cost of an added batch', async () => {
    show({ ...pending, needsAnotherPerson: true, totals: { lines: 1, surplus: 0, shortage: 0, withoutCost: 1 } }, [{ ...counted, batchNumber: 'Z5', isFound: true, batchId: undefined, unitCost: undefined, varianceValue: undefined }]);
    api.on(`PUT ${API}/t1/lines/l1/unit-cost`, () => ({ body: counted }));
    openAs(`${PAGE}/t1`, manager);
    expect(await screen.findByText(/another person has to approve it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.getByText(/Added batches without a cost: 1/)).toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: 'Cost of Panadol Z5' }));
    await userEvent.type(dialog().getByLabelText('Cost of one unit'), '3.5');
    await userEvent.click(dialog().getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(api.sent(`PUT ${API}/t1/lines/l1/unit-cost`)[0]?.body).toEqual({ unitCost: '3.5' }));
  });

  // SPEC-04 §8.3, NFR-04-011
  it('can be cancelled with a reason, in Arabic', async () => {
    show(pending, [counted]);
    api.on(`POST ${API}/t1/cancel`, () => ({ body: { ...stocktake, status: 'Cancelled', cancelledAt: '2026-12-28T11:00:00Z', cancelReason: 'عُدّ الرف مرتين بالخطأ' }, etag: '"8"' }));
    openAs(`${PAGE}/t1`, manager, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'إلغاء الجرد' }));
    await userEvent.type(dialog().getByLabelText('السبب'), 'عُدّ الرف مرتين بالخطأ');
    await userEvent.click(dialog().getByRole('button', { name: 'إلغاء الجرد' }));
    expect(await screen.findByText('أُلغي الجرد.')).toBeInTheDocument();
    expect(screen.getByText('عُدّ الرف مرتين بالخطأ')).toBeInTheDocument();
  });
});

// US-04-23-AC6
it('the menu entry follows the permission', async () => {
  api.on(`GET ${API}`, () => page([]));
  openAs(PAGE, counter);
  expect(await screen.findByRole('link', { name: 'Stocktakes' })).toBeInTheDocument();
});
it('is not in the menu of a cashier', async () => {
  openAs(PAGE, { permissions: ['sales.pos.sell'] });
  await screen.findByRole('navigation', { name: 'Main menu' });
  expect(screen.queryByRole('link', { name: 'Stocktakes' })).not.toBeInTheDocument();
  expect(api.sent(`GET ${API}`)).toEqual([]);
});

// US-04-25-AC8: a custom role that only approves reads everything, and gets nothing that the server refuses
it('somebody who only approves finds and reads stocktakes but does not count', async () => {
  const approver = { permissions: ['inventory.stocktakes.approve'] };
  api.on(`GET ${API}`, () => page([stocktake]));
  show({}, [{ ...line, countedQuantity: 44, expected: 47, variance: -3 }]);
  openAs(PAGE, approver);
  expect(await screen.findByRole('link', { name: 'Stocktakes' })).toBeInTheDocument();
  await userEvent.click(await screen.findByRole('link', { name: 'CAI01-STK-2026-000001' }));
  expect(cells((await within(await screen.findByRole('table', { name: 'Batches to count' })).findAllByRole('row'))[1]).slice(3, 6)).toEqual(['44', '47', '-3']);
  expect(screen.queryByRole('textbox', { name: 'Units of Panadol AB1' })).not.toBeInTheDocument();
  expect(screen.queryByLabelText('Time of the count')).not.toBeInTheDocument();
  for (const name of ['Finish the count', 'Cancel the stocktake', 'Add a batch', 'Leave out Panadol AB1']) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
});
it('somebody who only approves cannot start a stocktake', async () => {
  api.on(`GET ${API}`, () => page([stocktake]));
  openAs(PAGE, { permissions: ['inventory.stocktakes.approve'] });
  await screen.findByRole('link', { name: 'CAI01-STK-2026-000001' });
  expect(screen.queryByRole('link', { name: 'New stocktake' })).not.toBeInTheDocument();
});

// VR-04-018: the time on the wall of the branch, also around a change of the clocks
it.each([
  ['2026-12-28T09:12', 'Africa/Cairo', '2026-12-28T07:12:00.000Z'],
  ['2026-07-01T09:12', 'Africa/Cairo', '2026-07-01T06:12:00.000Z'],
  ['2026-12-28T00:05', 'Asia/Riyadh', '2026-12-27T21:05:00.000Z'],
  ['2026-03-29T03:30', 'Europe/Berlin', '2026-03-29T01:30:00.000Z'],
  ['2026-03-29T01:30', 'Europe/Berlin', '2026-03-29T00:30:00.000Z'],
])('reads %s in %s', (local, zone, moment) => {
  expect(momentIn(local, zone)).toBe(moment);
});
