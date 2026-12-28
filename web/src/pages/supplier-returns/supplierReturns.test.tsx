import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import { linesOf, MAX_LINES, newLine, withExpiring, type EligibleBatch, type ReturnLine, type SupplierReturn } from './supplierReturns';

stubApi();

const P = 'procurement.supplier-returns.';
const reader = [`${P}read`];
const keeper = [`${P}read`, `${P}create`, 'catalog.medicines.read', 'procurement.suppliers.read'];
const manager = [...keeper, `${P}post`, 'inventory.batches.override-fefo'];

const LIST = '/branches/b1/supplier-returns';
const RETURN = `${LIST}/r1`;
const PAGE = '/b/b1/procurement/supplier-returns';

const supplier = { id: 's1', code: 'SUP-1', nameAr: 'المتحدة للصيادلة', nameEn: 'United Pharmacists', status: 'Active' as const };
const panadol = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol Extra', tradeNameAr: null, strengthText: null, packSize: 20, isControlled: false };
const cold = { ...panadol, id: 'm2', tradeNameEn: 'Panadol Cold' };
const old: EligibleBatch = { batchId: 'x1', medicine: panadol, batchNumber: 'OLD1', expiryDate: '2026-11-30', state: 'Expired', available: 4 };
const fresh: EligibleBatch = { batchId: 'x2', medicine: panadol, batchNumber: 'NEW2', expiryDate: '2028-05-31', state: null, available: 10 };
const line: ReturnLine = { id: 'l1', medicine: panadol, batchId: 'x1', batchNumber: 'OLD1', expiryDate: '2026-11-30', quantity: 4, unitCost: 12.5, lineValue: 50, selectionMode: 'Fefo' };
const draft: SupplierReturn = {
  id: 'r1', status: 'Draft', number: null, supplier, reasonCode: 'Expired', notes: null, totalValue: 62.5, postedAt: null, postedBy: null, createdAt: '2026-12-20T08:00:00Z', createdBy: 'u1', needsAnotherPerson: false,
  lines: [line, { ...line, id: 'l2', batchId: 'x2', batchNumber: 'NEW2', expiryDate: '2028-05-31', quantity: 1, lineValue: 12.5 }],
};
const posted: SupplierReturn = { ...draft, status: 'Posted', number: 'CAI01-SRT-2026-000001', postedAt: '2026-12-24T08:00:00Z', postedBy: 'u1' };
const page = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, totalCount: items.length });
const lost = () => {
  throw new TypeError('connection lost');
};

let server: { saved: SupplierReturn; etag: number };
type Body = { lines: { medicineId: string; quantity: number; batchId: string | null }[] } & Record<string, unknown>;

beforeEach(() => {
  server = { saved: draft, etag: 1 };
  api.on(`GET ${RETURN}`, () => ({ body: server.saved, etag: String(server.etag) }));
  api.on(`POST ${LIST}`, () => ({ status: 201, body: server.saved, etag: '1' }));
  api.on(`PUT ${RETURN}`, ({ headers }) => (headers.get('If-Match') === String(server.etag) ? { body: server.saved, etag: String(++server.etag) } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
  api.on(`POST ${RETURN}/post`, () => ({ body: posted, etag: '9' }));
  api.on(`GET ${LIST}/eligible-batches`, ({ url }) => ({ body: { items: url.searchParams.get('expiring') ? [old, { ...old, batchId: 'x3', medicine: cold, available: 7 }] : url.searchParams.get('medicineId') === 'm1' ? [old, fresh] : [] } }));
  api.on('GET /suppliers', () => ({ body: page([supplier]) }));
  api.on('GET /suppliers/s1', () => ({ body: supplier }));
  api.on('GET /catalog/medicines/search', ({ url }) => ({ body: { items: url.searchParams.get('q') === '6221000000017' ? [{ ...panadol, dosageForm: { en: 'Tablet', ar: 'قرص' } }] : [] } }));
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const lineOf = (name: RegExp) => within(screen.getByRole('group', { name }));
const scan = async (code: string) => {
  const scanner = screen.getByRole('combobox', { name: 'Scan a barcode or search a medicine' });
  fireEvent.change(scanner, { target: { value: code } });
  fireEvent.keyDown(scanner, { key: 'Enter' });
  await act(async () => {});
};
const openDraft = async (permissions = manager, language: 'ar' | 'en' = 'en') => {
  const app = openAs(`${PAGE}/r1`, { permissions }, language);
  await screen.findByRole('group', { name: /Panadol Extra/ });
  return app;
};
const chooseSupplier = async () => {
  await userEvent.type(await screen.findByRole('combobox', { name: 'Supplier' }), 'united');
  await waitFor(() => expect(api.sent('GET /suppliers').some((r) => r.url.searchParams.get('search') === 'united')).toBe(true));
  await userEvent.click(await screen.findByRole('option', { name: 'United Pharmacists' }));
};
const bodies = (name: string) => api.sent(name).map((r) => r.body as Body);

describe('lines of the form', () => {
  it('put the batches of the first-expired rule together again and keep chosen ones apart', () => {
    const chosen = { ...line, id: 'l3', batchId: 'x9', quantity: 2, selectionMode: 'Manual' as const };
    expect(linesOf({ ...draft, lines: [...draft.lines, chosen] }, () => 'P').map((l) => [l.medicineId, l.quantity, l.batchId])).toEqual([['m1', '5', ''], ['m1', '2', 'x9']]);
  });

  it('take in what expires without losing what was typed', () => {
    const typed = [{ ...newLine('m1', 'P', '9') }, { ...newLine('m1', 'P', '2'), batchId: 'x1' }, { ...newLine('m1', 'P', '3'), batchId: 'x2' }];
    const { lines, left } = withExpiring(typed, [old, { ...old, batchId: 'x3', medicine: cold, available: 7 }], (b) => b.medicine.tradeNameEn);
    expect(lines.map((l) => [l.medicineId, l.quantity, l.batchId])).toEqual([['m1', '9', ''], ['m1', '3', 'x2'], ['m2', '7', '']]);
    expect(left).toBe(0);
    const full = Array.from({ length: MAX_LINES }, (_, i) => newLine(`y${i}`, 'Y', '1'));
    expect(withExpiring(full, [old], () => 'P')).toMatchObject({ left: 1, lines: { length: MAX_LINES } });
  });
});

describe('draft editor', () => {
  // US-05-16-AC1
  it('is filled in with a scanner, shows the batches and says what is reserved', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper });
    await chooseSupplier();
    await userEvent.selectOptions(screen.getByLabelText('Reason'), 'Expired');
    await scan('6221000000017');
    await waitFor(() => expect(lineOf(/^Line 1: Panadol Extra/).getByLabelText('Units')).toHaveFocus());
    expect(api.sent('GET /catalog/medicines/search')[0].url.searchParams.get('includeInactive')).toBe('true');
    expect(await lineOf(/^Line 1/).findByText('OLD1 · 11/2026 · Expired · available: 4')).toBeInTheDocument();
    expect(lineOf(/^Line 1/).getByText('Units of this supplier that can go back: 14')).toBeInTheDocument();
    await userEvent.keyboard('٥{Enter}');
    expect(screen.getByRole('combobox', { name: /Scan/ })).toHaveFocus();
    await scan('6221000000017');
    await waitFor(() => expect(lineOf(/^Line 1/).getByLabelText('Units')).toHaveFocus());
    expect(screen.queryByRole('group', { name: /^Line 2/ })).not.toBeInTheDocument();
    expect(lineOf(/^Line 1/).queryByLabelText('Batch')).not.toBeInTheDocument(); // choosing needs a permission

    await userEvent.click(button('Save and reserve'));
    expect(await screen.findByText(/These quantities are reserved now/)).toBeInTheDocument();
    expect(bodies(`POST ${LIST}`)).toEqual([{ supplierId: 's1', reasonCode: 'Expired', notes: '', lines: [{ medicineId: 'm1', quantity: 5, batchId: null }] }]);
    expect(window.location.pathname).toBe(`${PAGE}/r1`);
    expect(lineOf(/^Line 1/).getByText('OLD1: 4, NEW2: 1')).toBeInTheDocument();
    expect(screen.getByText('EGP 62.50')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post' })).not.toBeInTheDocument();
    await userEvent.type(lineOf(/^Line 1/).getByLabelText('Units'), '0');
    expect(screen.queryByText('OLD1: 4, NEW2: 1')).not.toBeInTheDocument();
  });

  it('creates one draft when the answer to the first save was lost', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper });
    await chooseSupplier();
    await userEvent.selectOptions(screen.getByLabelText('Reason'), 'Damaged');
    await scan('6221000000017');
    await userEvent.type(await screen.findByLabelText('Units'), '5');
    const answer = api.handlers[`POST ${LIST}`];
    api.on(`POST ${LIST}`, lost);
    await userEvent.click(button('Save and reserve'));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    api.on(`POST ${LIST}`, answer);
    await userEvent.click(button('Save and reserve'));
    await screen.findByText(/These quantities are reserved now/);
    const [first, second] = api.sent(`POST ${LIST}`);
    expect(first.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
  });

  it('adds everything of the supplier that expires', async () => {
    openAs(`${PAGE}/new`, { permissions: keeper });
    const add = await screen.findByRole('button', { name: 'Add everything expired or expiring soon' });
    expect(add).toBeDisabled();
    await chooseSupplier();
    await userEvent.click(add);
    expect(await screen.findByText(/The expired and soon expiring stock of this supplier was added/)).toBeInTheDocument();
    expect(lineOf(/^Line 1: Panadol Extra/).getByLabelText('Units')).toHaveValue('4');
    expect(lineOf(/^Line 2: Panadol Cold/).getByLabelText('Units')).toHaveValue('7');
    api.on(`GET ${LIST}/eligible-batches`, () => ({ body: { items: [] } }));
    await userEvent.click(add);
    expect(await screen.findByText('This supplier has no stock here that has expired or soon will.')).toBeInTheDocument();
  });

  // BR-05-018
  it('lets a user with the permission choose a batch', async () => {
    await openDraft();
    const batch = lineOf(/^Line 1/).getByLabelText('Batch');
    await within(batch).findByRole('option', { name: 'NEW2 · 05/2028 · available: 10' });
    await userEvent.selectOptions(batch, 'x2');
    await userEvent.click(button('Save and reserve'));
    await waitFor(() => expect(bodies(`PUT ${RETURN}`)[0].lines).toEqual([{ medicineId: 'm1', quantity: 5, batchId: 'x2' }]));
  });

  // US-05-16-AC2
  it('shows what is wrong in its line', async () => {
    await openDraft();
    const units = lineOf(/^Line 1/).getByLabelText('Units');
    await userEvent.clear(units);
    await userEvent.click(button('Save and reserve'));
    expect(await screen.findByText('Check these lines: 1')).toBeInTheDocument();
    expect(units).toHaveAccessibleDescription('Enter a whole number, more than zero.');
    expect(api.sent(`PUT ${RETURN}`)).toHaveLength(0);
    api.on(`PUT ${RETURN}`, () => ({ status: 422, body: { code: 'INVENTORY.INSUFFICIENT_STOCK', errors: { 'lines[0].quantity': ['INVENTORY.INSUFFICIENT_STOCK'] } } }));
    await userEvent.type(units, '99');
    await userEvent.click(button('Save and reserve'));
    await waitFor(() => expect(units).toHaveAccessibleDescription('There is not enough stock.'));
    await userEvent.click(button('Remove Panadol Extra'));
    await userEvent.click(button('Save and reserve'));
    expect(await screen.findAllByText('Add at least one medicine.')).not.toHaveLength(0);
  });

  it('keeps what was typed when somebody else changed the draft', async () => {
    await openDraft();
    server.etag = 7;
    await userEvent.type(screen.getByLabelText('Notes'), 'Letter 12');
    await userEvent.click(button('Save and reserve'));
    await userEvent.click(await screen.findByRole('button', { name: 'Save what I typed' }));
    await screen.findByText(/These quantities are reserved now/);
    expect(bodies(`PUT ${RETURN}`).at(-1)!.notes).toBe('Letter 12');
  });

  it('asks before typed values are lost, and deletes the draft on request', async () => {
    api.on(`DELETE ${RETURN}`, () => ({ status: 204 }));
    api.on(`GET ${LIST}`, () => ({ body: page([]) }));
    await openDraft();
    await userEvent.type(screen.getByLabelText('Notes'), 'x');
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    await userEvent.click(dialog().getByRole('button', { name: /stay/i }));
    await userEvent.click(button('Delete the draft'));
    await userEvent.click(dialog().getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('The draft was deleted, and its quantities can be sold again.')).toBeInTheDocument();
    expect(window.location.pathname).toBe(PAGE);
  });
});

describe('posting', () => {
  // US-05-17-AC1
  it('is confirmed, and repeated with the same key after a lost answer', async () => {
    await openDraft();
    const answer = api.handlers[`POST ${RETURN}/post`];
    api.on(`POST ${RETURN}/post`, lost);
    await userEvent.click(button('Post'));
    expect(await screen.findByText('Supplier: United Pharmacists. Batches: 2. Value: EGP 62.50')).toBeInTheDocument();
    expect(api.sent(`PUT ${RETURN}`)).toHaveLength(0); // nothing was changed
    await userEvent.click(dialog().getByRole('button', { name: 'Take out of stock' }));
    expect(await dialog().findByRole('alert')).toBeInTheDocument();
    api.on(`POST ${RETURN}/post`, answer);
    await userEvent.click(dialog().getByRole('button', { name: 'Take out of stock' }));
    expect(await screen.findByRole('heading', { level: 1, name: posted.number! })).toBeInTheDocument();
    expect(screen.getByText(/The quantities have left the stock/)).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${RETURN}/post`);
    expect([second.headers.get('Idempotency-Key'), second.headers.get('If-Match')]).toEqual([first.headers.get('Idempotency-Key'), '1']);
  });

  it('saves changes first', async () => {
    await openDraft();
    await userEvent.type(screen.getByLabelText('Notes'), 'x');
    await userEvent.click(button('Post'));
    await screen.findByRole('dialog');
    expect(api.sent(`PUT ${RETURN}`)).toHaveLength(1);
    await userEvent.click(dialog().getByRole('button', { name: 'Take out of stock' }));
    await screen.findByRole('heading', { level: 1, name: posted.number! });
    expect(api.sent(`POST ${RETURN}/post`)[0].headers.get('If-Match')).toBe('2');
  });
});

describe('controlled medicines', () => {
  const controlled = { ...draft, lines: [{ ...line, medicine: { ...panadol, isControlled: true } }] };
  const required = /is posted by somebody who did not write or change it/;

  it('are posted by another person, who must leave the draft as it is', async () => {
    server.saved = controlled;
    await openDraft();
    expect(screen.getByText(/You can post it as it is/)).toBeInTheDocument();
    await userEvent.click(button('Post'));
    expect(await dialog().findByText(/not written into the controlled medicines register/)).toBeInTheDocument();
    api.on(`POST ${RETURN}/post`, () => ({ status: 403, body: { code: 'PROCUREMENT.RETURN_SECOND_PERSON_REQUIRED' } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Take out of stock' }));
    expect(await dialog().findByRole('alert')).toHaveTextContent(/somebody who did not write or change it has to post it/);
    await userEvent.click(dialog().getByRole('button', { name: 'Cancel' }));
    await userEvent.type(screen.getByLabelText('Notes'), 'x');
    expect(screen.getByText(required)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post' })).not.toBeInTheDocument();
  });

  it.each([['the editor', manager], ['the page without the editor', [`${P}read`, `${P}post`]]])('are not posted by their writer: %s', async (_, permissions) => {
    server.saved = { ...controlled, needsAnotherPerson: true };
    openAs(`${PAGE}/r1`, { permissions });
    expect(await screen.findByText(required)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post' })).not.toBeInTheDocument();
  });

  it('open no confirmation when the first save shows that another person is needed', async () => {
    server.saved = { ...controlled, needsAnotherPerson: true };
    openAs(`${PAGE}/new`, { permissions: manager });
    await chooseSupplier();
    await userEvent.selectOptions(screen.getByLabelText('Reason'), 'Expired');
    await scan('6221000000017');
    await userEvent.type(await screen.findByLabelText('Units'), '4');
    await userEvent.click(button('Post'));
    expect(await screen.findByText(required)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('finished return and list', () => {
  it('is printed with a place for the signatures', async () => {
    server.saved = posted;
    const print = vi.fn();
    vi.stubGlobal('print', print);
    openAs(`${PAGE}/r1`, { permissions: reader });
    const row = within(await screen.findByRole('table', { name: 'What goes back' })).getAllByRole('row')[1];
    for (const text of ['Panadol Extra', 'OLD1', '11/2026', '4', 'EGP 12.50', 'EGP 50.00']) expect(row).toHaveTextContent(text);
    expect(within(screen.getByRole('article')).getByText("Received by the supplier's representative")).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post' })).not.toBeInTheDocument();
    await userEvent.click(button('Print A4'));
    expect(print).toHaveBeenCalled();
    window.dispatchEvent(new Event('afterprint'));
  });

  it('is filtered in the address', async () => {
    api.on(`GET ${LIST}`, () => ({ body: page([{ ...draft, businessDate: null, lineCount: 2 }, { ...posted, id: 'r2', businessDate: '2026-12-24', lineCount: 2 }]) }));
    openAs(`${PAGE}?supplierId=s1`, { permissions: reader });
    expect(await screen.findByRole('link', { name: posted.number! })).toHaveAttribute('href', `${PAGE}/r2`);
    expect(screen.getByRole('link', { name: 'Draft of 20/12/2026' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Return goods' })).not.toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Reason'), 'Recall');
    await waitFor(() => expect(Object.fromEntries(api.sent(`GET ${LIST}`).at(-1)!.url.searchParams)).toEqual({ reasonCode: 'Recall', supplierId: 's1' }));
  });

  // US-05-16-AC3
  it('is not open to a cashier', async () => {
    openAs(PAGE, { permissions: ['sales.pos.sell'] });
    expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
    expect(api.sent(`GET ${LIST}`)).toHaveLength(0);
  });

  it('offers no new return to a reader', async () => {
    openAs(`${PAGE}/new`, { permissions: reader });
    expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
  });
});

describe.each(['ar', 'en'] as const)('accessibility in %s', (language) => {
  beforeEach(() => void vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null)); // jsdom has none and complains
  it.each(['draft', 'posted'])('%s has no violation', async (what) => {
    server.saved = what === 'draft' ? draft : posted;
    if (what === 'draft') await openDraft(manager, language);
    else {
      openAs(`${PAGE}/r1`, { permissions: reader }, language);
      await screen.findByRole('table');
    }
    const { violations } = await axe.run(document, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'], rules: { 'color-contrast': { enabled: false } } });
    expect(violations.map((v) => v.id)).toEqual([]);
  });
});
