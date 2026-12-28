import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Batch, DocumentLine, StockDocument } from './documents';

stubApi();

const I = 'inventory.';
const COSTS = 'reports.inventory.read';
const keeper = [`${I}movements.read`, `${I}batches.read`, `${I}adjustments.create`, `${I}write-offs.create`, 'catalog.medicines.read', COSTS];
const manager = [...keeper, `${I}adjustments.approve`, `${I}write-offs.approve`];
const owner = [...manager, `${I}opening-balances.manage`];

const API = '/branches/b1/inventory';
const PAGE = '/b/b1/inventory';
const [OPENING, ADJUSTMENTS, WRITE_OFFS] = ['opening-balances', 'adjustments', 'write-offs'];

const panadol = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol Extra', tradeNameAr: null, strengthText: null, packSize: 20 };
const batch: Batch = { id: 'x1', medicine: panadol, batchNumber: 'A1', expiryDate: '2028-05-31', onHand: 50, reserved: 0, ineligibleReason: null };
const line: DocumentLine = { id: 'l1', medicine: panadol, direction: 'Decrease', batchId: 'x1', batchNumber: 'A1', expiryDate: '2028-05-31', unitCost: 12.5, sellingPriceOverride: null, quantity: 4, reasonCode: 'TheftOrLoss', note: null };
const draft: StockDocument = {
  id: 'd1', type: 'StockAdjustment', number: null, status: 'Draft', note: null, lineCount: 1, value: 0, createdAt: '2026-12-24T08:00:00Z', createdBy: 'u2', editedBy: [],
  submittedAt: null, submittedBy: null, approvedAt: null, approvedBy: null, rejectedAt: null, rejectedBy: null, rejectionReason: null, lines: [line],
};
const pending: StockDocument = { ...draft, status: 'PendingApproval', number: 'CAI01-ADJ-2026-000001', value: 2400, submittedAt: '2026-12-24T09:00:00Z', submittedBy: 'u2' };
const posted: StockDocument = { ...pending, status: 'Posted' };
const opening: StockDocument = { ...draft, type: 'OpeningBalance', createdBy: 'u1', lines: [{ ...line, direction: 'Increase', batchId: null, quantity: 103, reasonCode: null }] };
const page = <T,>(items: T[]) => ({ items, page: 1, pageSize: 25, totalCount: items.length });

/** The document on the server; saving stores only that it changed, as its answer has no lines. */
let server: { document: StockDocument; etag: number };
let closed: boolean;
type Body = { lines: Record<string, unknown>[] } & Record<string, unknown>;

beforeEach(() => {
  server = { document: draft, etag: 1 };
  closed = false;
  for (const path of [OPENING, ADJUSTMENTS, WRITE_OFFS]) {
    const store = (body: Body) => {
      const { lines: _lines, ...rest } = server.document;
      return { body: { ...rest, lineCount: body.lines.length }, etag: String(++server.etag) };
    };
    api.on(`GET ${API}/${path}`, () => ({ body: page([server.document]) }));
    api.on(`GET ${API}/${path}/d1`, () => ({ body: server.document, etag: String(server.etag) }));
    api.on(`POST ${API}/${path}`, ({ body }) => ({ status: 201, ...store(body as Body) }));
    api.on(`PUT ${API}/${path}/d1`, ({ body, headers }) => (headers.get('If-Match') === String(server.etag) ? store(body as Body) : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
  }
  api.on(`GET ${API}/${OPENING}/lock`, () => ({ body: { locked: closed, lockedAt: closed ? '2026-12-24T10:00:00Z' : null, lockedBy: closed ? 'u1' : null } }));
  api.on(`GET ${API}/batches`, () => ({ body: page([batch]) }));
  api.on(`GET ${API}/batches/x1`, () => ({ body: { ...batch, batchNumber: 'WRONG' } }));
  api.on('GET /catalog/medicines/m1', () => ({ body: panadol }));
  api.on('GET /catalog/medicines/search', () => ({ body: { items: [{ ...panadol, dosageForm: { en: 'Tablet', ar: 'قرص' } }] } }));
});

const button = (name: string | RegExp) => screen.getByRole('button', { name });
const dialog = () => within(screen.getByRole('dialog'));
const scanner = () => screen.getByRole('combobox', { name: 'Scan a barcode or search a medicine' });
const lineOf = (number: number) => within(screen.getByRole('group', { name: new RegExp(`^Line ${number}:`) }));
const lastBody = (name: string) => api.sent(name).at(-1)!.body as Body;
const scan = async () => {
  fireEvent.change(await screen.findByRole('combobox', { name: 'Scan a barcode or search a medicine' }), { target: { value: '6221000000017' } });
  fireEvent.keyDown(scanner(), { key: 'Enter' });
  await act(async () => {});
};
const open = async (path: string, permissions = owner) => {
  const app = openAs(`${PAGE}/${path}/d1`, { permissions });
  await screen.findAllByRole('group', { name: /Panadol Extra/ });
  return app;
};
/** A refusal of the server for the next submission. */
const refuse = (path: string, action: string, status: number, body: object) => api.on(`POST ${API}/${path}/d1/${action}`, () => ({ status, body }));
const submit = async (name: string, confirm: string) => {
  await userEvent.click(button(name));
  await userEvent.click(await screen.findByRole('button', { name: confirm }));
};

describe('opening balances', () => {
  // US-04-09-AC1, US-04-09-AC2, US-04-09-AC6
  it('are typed in packs and units, saved and posted once with the same key after a lost answer', async () => {
    openAs(`${PAGE}/${OPENING}/new`, { permissions: owner });
    await scan();
    await waitFor(() => expect(lineOf(1).getByLabelText('Batch')).toHaveFocus());
    expect(await lineOf(1).findByText('Units in a pack: 20')).toBeInTheDocument();
    await userEvent.keyboard('a1{Enter}0528{Enter}5{Enter}٣{Enter}10.0000{Enter}{Enter}');
    expect(scanner()).toHaveFocus();
    expect(api.sent(`POST ${API}/${OPENING}`)).toHaveLength(0); // Enter never sent the form
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect(lastBody(`POST ${API}/${OPENING}`)).toEqual({ note: '', lines: [{ medicineId: 'm1', batchNumber: 'a1', expiry: '05/2028', unitCost: '10.0000', packs: 5, units: 3, sellingPriceOverride: null }] });
    await waitFor(() => expect(window.location.pathname).toBe(`${PAGE}/${OPENING}/d1`));
    expect(lineOf(1).getByLabelText('Batch')).toHaveValue('a1'); // the editor stayed open

    refuse(OPENING, 'post', 503, { code: 'COMMON.LOCK_TIMEOUT' });
    await submit('Post', 'Add to stock');
    await screen.findByText(/busy/i);
    api.on(`POST ${API}/${OPENING}/d1/post`, () => {
      server.document = { ...opening, status: 'Posted', number: 'CAI01-OPB-2026-000001' };
      return { body: server.document };
    });
    await submit('Post', 'Add to stock');
    expect(await screen.findByRole('heading', { name: 'CAI01-OPB-2026-000001' })).toBeInTheDocument();
    expect(screen.getByText('Posted. Stock has changed.')).toBeInTheDocument();
    const [first, second] = api.sent(`POST ${API}/${OPENING}/d1/post`);
    expect(first.headers.get('Idempotency-Key')).toBeTruthy();
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
    expect(api.sent(`PUT ${API}/${OPENING}/d1`)).toHaveLength(0); // nothing had changed
  });

  // US-04-09-AC2, US-04-09-AC5
  it('show a saved quantity in packs and units, and every wrong field before sending', async () => {
    server.document = opening;
    await open(OPENING);
    const first = lineOf(1);
    expect(first.getByLabelText('Packs')).toHaveValue('5');
    expect(first.getByLabelText('Loose units')).toHaveValue('3');
    for (const [name, text] of [['Batch', 'a_1'], ['Expiry', '13/2028'], ['Cost per unit', '-1'], ['Own pack price', '0'], ['Packs', '0'], ['Loose units', '0']]) {
      await userEvent.clear(first.getByLabelText(name));
      await userEvent.type(first.getByLabelText(name), text);
    }
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText('Check these lines: 1')).toBeInTheDocument();
    for (const [name, text] of [['Batch', /batch number/], ['Expiry', /valid expiry/], ['Cost per unit', /valid cost/], ['Own pack price', /above zero/], ['Loose units', /valid quantity/]] as const) {
      expect(first.getByLabelText(name)).toHaveAccessibleDescription(text);
    }
    expect(api.sent(`PUT ${API}/${OPENING}/d1`)).toHaveLength(0);
  });

  // US-04-09-AC5
  it('put the refusals of the server in the right line, also a price that differs from the one in stock', async () => {
    server.document = opening;
    await open(OPENING);
    await userEvent.type(lineOf(1).getByLabelText('Own pack price'), '95');
    api.on(`PUT ${API}/${OPENING}/d1`, () => ({ status: 422, body: { code: 'COMMON.VALIDATION_FAILED', errors: { 'lines[0].sellingPriceOverride': ['INVENTORY.SELLING_PRICE_INVALID'], 'lines[0].expiryDate': ['INVENTORY.BATCH_EXPIRY_MISMATCH'] } } }));
    await userEvent.click(button('Save the draft'));
    await waitFor(() => expect(lineOf(1).getByLabelText('Own pack price')).toHaveAccessibleDescription(/another selling price/));
    expect(lineOf(1).getByLabelText('Expiry')).toHaveAccessibleDescription(/another expiry date/);
    expect(screen.queryByText(/above zero/)).not.toBeInTheDocument();
  });

  it('name the recorded expiry date when the posting finds another one', async () => {
    server.document = opening;
    await open(OPENING);
    refuse(OPENING, 'post', 422, { code: 'INVENTORY.BATCH_EXPIRY_MISMATCH', medicineId: 'm1', batchNumber: 'A1', existingExpiryDate: '2028-06-30' });
    await submit('Post', 'Add to stock');
    expect(await screen.findByText('06/2028')).toBeInTheDocument();
    expect(lineOf(1).getByLabelText('Expiry')).toHaveAccessibleDescription(/another expiry date/);
  });

  // US-04-09-AC5: an imported draft can have 5,000 lines
  it('draw a long draft in pages, send all of it and open the page of a wrong line', async () => {
    server.document = { ...opening, lineCount: 120, lines: Array.from({ length: 120 }, (_, i) => ({ ...opening.lines![0], id: `l${i}`, batchNumber: `B${i}` })) };
    await open(OPENING);
    expect(screen.getAllByRole('group')).toHaveLength(50);
    await userEvent.click(button('Next'));
    await userEvent.click(button('Next'));
    expect(lineOf(120).getByLabelText('Batch')).toHaveValue('B119');
    await userEvent.clear(lineOf(120).getByLabelText('Batch'));
    await userEvent.click(button('Previous'));
    await userEvent.click(button('Previous'));
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText('Check these lines: 120')).toBeInTheDocument();
    await userEvent.type(lineOf(120).getByLabelText('Batch'), 'Z9');
    await userEvent.click(button('Save the draft'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect(lastBody(`PUT ${API}/${OPENING}/d1`).lines.map((l) => l.batchNumber)).toEqual([...Array.from({ length: 119 }, (_, i) => `B${i}`), 'Z9']);
  }, 20_000);

  // US-04-09-AC4
  it('are closed for good after a confirmation, and then nothing can be entered', async () => {
    server.document = opening;
    openAs(`${PAGE}/${OPENING}`, { permissions: owner });
    expect(await screen.findByRole('link', { name: 'New opening balance' })).toBeInTheDocument();
    api.on(`POST ${API}/${OPENING}/lock`, () => {
      closed = true;
      return { body: { locked: true, lockedAt: '2026-12-24T10:00:00Z', lockedBy: 'u1' } };
    });
    await userEvent.click(button('Close opening balances'));
    expect(dialog().getByText('This cannot be undone.')).toBeInTheDocument();
    expect(api.sent(`POST ${API}/${OPENING}/lock`)).toHaveLength(0);
    await userEvent.click(dialog().getByRole('button', { name: 'Close for good' }));
    expect(await screen.findByText(/opening balances of this branch are closed/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New opening balance' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Import from a file' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('link', { name: /Draft of/ }));
    expect(await screen.findByRole('table', { name: 'Lines' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post' })).not.toBeInTheDocument();
  });

  // US-04-09-AC4
  it('explain a posting after somebody else closed them, and leave the draft', async () => {
    server.document = opening;
    await open(OPENING);
    refuse(OPENING, 'post', 409, { code: 'INVENTORY.OPENING_BALANCE_LOCKED' });
    await submit('Post', 'Add to stock');
    closed = true;
    await userEvent.click(await screen.findByRole('button', { name: 'Reload' }));
    expect(await screen.findByText(/closed\. Correct stock with adjustments/)).toBeInTheDocument();
  });

  // US-04-09-AC7, US-04-10-AC6
  it('are not open to someone without the permission', async () => {
    for (const path of ['', '/new', '/import']) {
      const { unmount } = openAs(`${PAGE}/${OPENING}${path}`, { permissions: keeper });
      expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
      unmount();
    }
    expect(api.requests.filter((r) => r.name.includes(OPENING))).toHaveLength(0);
  });
});

describe('import of opening balances', () => {
  const IMPORT = `POST ${API}/${OPENING}/import`;
  const choose = async (text = 'medicineCode') => {
    openAs(`${PAGE}/${OPENING}/import`, { permissions: owner });
    await userEvent.upload(await screen.findByLabelText('Choose a CSV file'), new File([text], 'stock.csv', { type: 'text/csv' }));
  };

  // US-04-10-AC1, US-04-10-AC4
  it('opens the draft that was made and says what was joined', async () => {
    server.document = opening;
    api.on(IMPORT, () => ({ status: 201, body: { document: { ...opening, lines: undefined }, rowsRead: 2000, linesCreated: 1999, merged: 1 } }));
    await choose();
    expect(await screen.findByText(/Rows: 2,000. Lines: 1,999. Joined with an equal line: 1./)).toBeInTheDocument();
    expect(await screen.findByRole('group', { name: /Panadol Extra/ })).toBeInTheDocument();
    expect((api.sent(IMPORT)[0].body as FormData).get('file')).toBeInstanceOf(File);
  });

  // US-04-10-AC2, US-04-10-AC5
  it('lists every wrong row with its column and what is wrong', async () => {
    const rowErrors = [
      { row: 15, column: 'medicineCode', code: 'COMMON.NOT_FOUND' }, { row: 40, column: 'expiry', code: 'INVENTORY.EXPIRY_DATE_INVALID' }, { row: 41, column: '', code: 'INVENTORY.IMPORT_COLUMN_COUNT' },
      { row: 42, column: 'sellingPriceOverride', code: 'INVENTORY.SELLING_PRICE_INVALID' },
    ];
    api.on(IMPORT, () => ({ status: 422, body: { code: 'INVENTORY.IMPORT_VALIDATION_FAILED', rowErrors, totalErrorCount: 1204 } }));
    await choose();
    const rows = within(await screen.findByRole('table', { name: 'Rows to correct' })).getAllByRole('row').slice(1);
    expect(rows.map((r) => r.textContent)).toEqual([
      '15medicineCodeNo medicine has this code or barcode.', '40expiryEnter a valid expiry date.',
      '41Whole rowThe row has more cells than the file has columns. Write decimals with a point: 12.50',
      '42sellingPriceOverrideEnter a price above zero with a decimal point. The same batch cannot have two prices, in the file or in stock.',
    ]);
    expect(screen.getByText(/^The first 4 of 1,204 errors/)).toBeInTheDocument();
    expect(screen.getByText('stock.csv')).toBeInTheDocument();
    expect(window.location.pathname).toBe(`${PAGE}/${OPENING}/import`);
  });

  // US-04-10-AC3
  it('says why a file was refused', async () => {
    api.on(IMPORT, () => ({ status: 400, body: { code: 'INVENTORY.IMPORT_FILE_INVALID', reason: "The column 'batchNumber' is missing." } }));
    await choose();
    expect(await screen.findByText("The column 'batchNumber' is missing.")).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('The file cannot be imported');
  });

  // US-04-10-AC6
  it('is not offered when the opening balances are closed', async () => {
    closed = true;
    openAs(`${PAGE}/${OPENING}/import`, { permissions: owner });
    expect(await screen.findByText(/opening balances of this branch are closed/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Choose a CSV file')).not.toBeInTheDocument();
  });
});

describe('adjustments', () => {
  // US-04-11-AC1, US-04-11-AC2
  it('take a batch of the medicine and wait for approval when the server says so', async () => {
    openAs(`${PAGE}/${ADJUSTMENTS}/new`, { permissions: keeper });
    await scan();
    const pick = await screen.findByRole('button', { name: 'Choose batch A1 · 05/2028' });
    await waitFor(() => expect(pick).toHaveFocus());
    expect(Object.fromEntries(api.sent(`GET ${API}/batches`)[0].url.searchParams)).toEqual({ medicineId: 'm1', onlyWithStock: 'true', pageSize: '100' });
    await userEvent.click(pick);
    await waitFor(() => expect(lineOf(1).getByLabelText('Correction')).toHaveFocus());
    expect(lineOf(1).getByText('In stock: 50')).toBeInTheDocument();
    await userEvent.click(button('Submit'));
    await waitFor(() => expect(lineOf(1).getByLabelText('Reason')).toHaveAccessibleDescription('This field is required.'));
    await userEvent.selectOptions(lineOf(1).getByLabelText('Correction'), 'Take out of stock');
    await userEvent.type(lineOf(1).getByLabelText('Units'), '4');
    await userEvent.selectOptions(lineOf(1).getByLabelText('Reason'), 'Theft or loss');
    api.on(`POST ${API}/${ADJUSTMENTS}/d1/submit`, () => {
      server.document = pending;
      return { body: pending };
    });
    await submit('Submit', 'Submit the adjustment');
    expect(await screen.findByRole('heading', { name: pending.number! })).toBeInTheDocument();
    expect(screen.getByText(/Waits for the approval of a second person/)).toBeInTheDocument();
    expect(lastBody(`POST ${API}/${ADJUSTMENTS}`)).toEqual({ note: '', lines: [{ batchId: 'x1', direction: 'Decrease', quantity: 4, reasonCode: 'TheftOrLoss', note: null }] });
    expect(api.sent(`POST ${API}/${ADJUSTMENTS}/d1/submit`)[0].headers.get('Idempotency-Key')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  // US-04-11-AC4
  it('name the batches that have too little stock and stay a draft', async () => {
    await open(ADJUSTMENTS, keeper);
    refuse(ADJUSTMENTS, 'submit', 409, { code: 'INVENTORY.INSUFFICIENT_STOCK', shortages: [{ batchId: 'x1', medicineId: 'm1', requested: 4, sellable: 2 }] });
    await submit('Submit', 'Submit the adjustment');
    expect(await screen.findByText('Units in the document: 4. Available: 2.')).toBeInTheDocument();
    expect(lineOf(1).getByLabelText('Units')).toHaveAccessibleDescription('There is not enough stock.');
    expect(button('Save the draft')).toBeInTheDocument();
  });

  // US-04-11-AC5
  it('need a note for another reason', async () => {
    await open(ADJUSTMENTS, keeper);
    await userEvent.selectOptions(lineOf(1).getByLabelText('Reason'), 'Other');
    await userEvent.type(lineOf(1).getByLabelText('Note or reason'), 'fix');
    await userEvent.click(button('Save the draft'));
    await waitFor(() => expect(lineOf(1).getByLabelText('Note or reason')).toHaveAccessibleDescription(/10 to 500/));
    expect(api.sent(`PUT ${API}/${ADJUSTMENTS}/d1`)).toHaveLength(0);
  });

  // US-04-11-AC6
  it('record found stock in a batch that is not in the system, without inventing its cost', async () => {
    openAs(`${PAGE}/${ADJUSTMENTS}/new`, { permissions: keeper.filter((p) => p !== COSTS) });
    await scan();
    await userEvent.click(await screen.findByRole('button', { name: 'Batch not in the list' }));
    const first = lineOf(1);
    expect(first.getByLabelText('Reason')).toHaveValue('FoundStock');
    expect(first.getByLabelText('Cost per unit')).toHaveAccessibleDescription(/last purchase cost, also instead of one saved before/);
    await userEvent.type(first.getByLabelText('Batch'), 'F9');
    await userEvent.type(first.getByLabelText('Expiry'), '10/2028');
    await userEvent.type(first.getByLabelText('Units'), '12');
    await userEvent.click(button('Save the draft'));
    await screen.findByText(/The draft is saved/);
    expect(lastBody(`POST ${API}/${ADJUSTMENTS}`).lines).toEqual([{ newBatch: { medicineId: 'm1', batchNumber: 'F9', expiry: '10/2028', unitCost: null, sellingPriceOverride: null }, quantity: 12, reasonCode: 'FoundStock', note: null }]);
  });

  // US-04-11-AC7
  it('correct the label of a batch, and show the wrong one beside the right one', async () => {
    server.document = { ...draft, lines: [{ ...line, direction: 'Reclassify', reasonCode: 'Reclassification', batchNumber: 'A1', expiryDate: '2028-07-31' }] };
    const { unmount } = await open(ADJUSTMENTS, keeper);
    expect(await screen.findByRole('group', { name: /WRONG · 05\/2028/ })).toBeInTheDocument();
    expect(lineOf(1).queryByLabelText('Reason')).not.toBeInTheDocument();
    await userEvent.clear(lineOf(1).getByLabelText('Right batch number'));
    await userEvent.clear(lineOf(1).getByLabelText('Right expiry'));
    await userEvent.click(button('Save the draft'));
    await waitFor(() => expect(lineOf(1).getByLabelText('Right batch number')).toHaveAccessibleDescription(/another batch number or expiry/));
    await userEvent.type(lineOf(1).getByLabelText('Right expiry'), '08/2028');
    await userEvent.click(button('Save the draft'));
    await screen.findByText(/The draft is saved/);
    expect(lastBody(`PUT ${API}/${ADJUSTMENTS}/d1`).lines).toEqual([{ batchId: 'x1', newBatch: { batchNumber: null, expiry: '08/2028' }, quantity: 4, reasonCode: 'Reclassification', note: null }]);
    unmount();

    server.document = { ...posted, lines: server.document.lines };
    openAs(`${PAGE}/${ADJUSTMENTS}/d1`, { permissions: keeper });
    expect(await screen.findByText('WRONG · 05/2028')).toBeInTheDocument();
    expect(screen.getByText('A1 · 07/2028')).toBeInTheDocument();
  });

  // BR-04-036
  it('offer a price of its own for found stock only to those who may change prices', async () => {
    server.document = { ...draft, lines: [{ ...line, direction: 'Increase', batchId: null, reasonCode: 'FoundStock', sellingPriceOverride: 95 }] };
    const { unmount } = await open(ADJUSTMENTS, [...keeper, 'catalog.prices.update']);
    expect(lineOf(1).getByLabelText('Own pack price')).toHaveValue('95');
    unmount();

    await open(ADJUSTMENTS, keeper);
    expect(lineOf(1).queryByLabelText('Own pack price')).not.toBeInTheDocument();
    expect(lineOf(1).getByText(/EGP\s95/)).toBeInTheDocument(); // a manager entered it, and it is not lost silently
    api.on(`PUT ${API}/${ADJUSTMENTS}/d1`, () => ({ status: 403, body: { code: 'IDENTITY.PERMISSION_DENIED', errors: { 'lines[0].newBatch.sellingPriceOverride': ['IDENTITY.PERMISSION_DENIED'] } } }));
    await userEvent.type(lineOf(1).getByLabelText('Batch'), 'X');
    await userEvent.click(button('Save the draft'));
    expect(await lineOf(1).findByRole('alert')).toHaveTextContent(/may not set the price of another batch/);
    expect(lastBody(`PUT ${API}/${ADJUSTMENTS}/d1`).lines[0].newBatch).toMatchObject({ batchNumber: 'A1X', sellingPriceOverride: '95' });

    await scan();
    await userEvent.click(await screen.findByRole('button', { name: 'Batch not in the list' }));
    expect(lineOf(2).queryByText('Own pack price')).not.toBeInTheDocument();
  });

  // FR-04-038, BR-04-012
  it('say before saving that a batch in stock has another price than the one that is corrected', async () => {
    const target = `GET ${API}/batches/x1/reclassification-target`;
    api.on(target, ({ url }) => ({ body: url.searchParams.get('batchNumber') === 'A2' ? { exists: true, currentPrice: null, targetPrice: 95 } : { exists: false, currentPrice: null, targetPrice: null } }));
    server.document = { ...draft, lines: [{ ...line, direction: 'Reclassify', reasonCode: 'Reclassification', batchNumber: 'A3', expiryDate: '2028-05-31' }] };
    const { unmount } = await open(ADJUSTMENTS, keeper);
    await waitFor(() => expect(Object.fromEntries(api.sent(target).at(-1)!.url.searchParams)).toEqual({ batchNumber: 'A3', expiry: '05/2028' }));
    expect(screen.queryByText(/already in stock/)).not.toBeInTheDocument(); // a new batch keeps the price
    await userEvent.clear(lineOf(1).getByLabelText('Right batch number'));
    await userEvent.type(lineOf(1).getByLabelText('Right batch number'), 'A2');
    expect(await lineOf(1).findByText(/already in stock with its own pack price: EGP\s95.*sold at this price/)).toBeInTheDocument();
    unmount();

    api.on(target, () => ({ body: { exists: true, currentPrice: 80, targetPrice: null } }));
    const { unmount: close } = await open(ADJUSTMENTS, keeper);
    expect(await lineOf(1).findByText(/without a price of its own.*usual price, not at EGP\s80/)).toBeInTheDocument();
    close();

    api.on(target, () => ({ body: { exists: true, currentPrice: 95, targetPrice: 95 } }));
    const before = api.sent(target).length;
    await open(ADJUSTMENTS, keeper);
    await waitFor(() => expect(api.sent(target).length).toBeGreaterThan(before));
    await act(async () => {});
    expect(screen.queryByText(/already in stock/)).not.toBeInTheDocument();
  });

  it('keep what was typed when somebody else saved the draft, also before submitting', async () => {
    await open(ADJUSTMENTS, keeper);
    server.etag = 5;
    await userEvent.click(button('Submit'));
    expect(await screen.findByText(/What you typed is still here/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await userEvent.type(lineOf(1).getByLabelText('Units'), '0');
    await userEvent.click(button('Save what I typed'));
    expect(await screen.findByText(/The draft is saved/)).toBeInTheDocument();
    expect(lastBody(`PUT ${API}/${ADJUSTMENTS}/d1`).lines[0].quantity).toBe(40);
  });

  // US-04-11: the dialog can stay open for minutes
  it('are not submitted when somebody else saved the draft while the confirmation was open', async () => {
    await open(ADJUSTMENTS, keeper);
    api.on(`POST ${API}/${ADJUSTMENTS}/d1/submit`, ({ headers }) =>
      headers.get('If-Match') === String(server.etag) ? { body: posted } : { status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } },
    );
    await userEvent.click(button('Submit'));
    const confirm = await screen.findByRole('button', { name: 'Submit the adjustment' });
    server.etag = 5;
    await userEvent.click(confirm);
    expect(await screen.findByText(/What you typed is still here/)).toBeInTheDocument();
    expect(api.sent(`POST ${API}/${ADJUSTMENTS}/d1/submit`)[0].headers.get('If-Match')).toBe('1');
  });

  // US-04-11-AC8
  it('are only read by someone who may not create them, without costs when the server leaves them out', async () => {
    server.document = { ...posted, value: undefined, lines: [{ ...line, unitCost: undefined }] };
    openAs(`${PAGE}/${ADJUSTMENTS}/d1`, { permissions: [`${I}movements.read`] });
    const table = await screen.findByRole('table', { name: 'Lines' });
    expect(within(table).queryByRole('columnheader', { name: 'Cost per unit' })).not.toBeInTheDocument();
    expect(document.body).not.toHaveTextContent(/EGP|Value at cost/);
    api.on(`GET ${API}/${ADJUSTMENTS}`, () => ({ body: page([server.document]) }));
    await userEvent.click(screen.getByRole('link', { name: 'Stock adjustments' }));
    expect(await screen.findByRole('link', { name: posted.number! })).toHaveAttribute('href', `${PAGE}/${ADJUSTMENTS}/d1`);
    expect(screen.queryByRole('columnheader', { name: 'Value at cost' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New adjustment' })).not.toBeInTheDocument();
  });
});

// BR-04-033
describe('discarding a draft', () => {
  const discard = async () => {
    await userEvent.click(button('Discard the draft'));
    await userEvent.click(dialog().getByRole('button', { name: 'Delete' }));
  };

  it('deletes the version on the screen after a confirmation and returns to the list', async () => {
    api.on(`DELETE ${API}/${ADJUSTMENTS}/d1`, () => ({ status: 204 }));
    await open(ADJUSTMENTS, keeper);
    await userEvent.click(button('Discard the draft'));
    expect(api.sent(`DELETE ${API}/${ADJUSTMENTS}/d1`)).toHaveLength(0);
    await userEvent.click(dialog().getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('The draft was deleted.')).toBeInTheDocument();
    expect(window.location.pathname).toBe(`${PAGE}/${ADJUSTMENTS}`);
    expect(api.sent(`DELETE ${API}/${ADJUSTMENTS}/d1`)[0].headers.get('If-Match')).toBe('1');
  });

  it('keeps a draft that somebody else changed, and says so', async () => {
    api.on(`DELETE ${API}/${ADJUSTMENTS}/d1`, () => ({ status: 412, body: { code: 'COMMON.CONCURRENCY_CONFLICT' } }));
    await open(ADJUSTMENTS, keeper);
    await discard();
    expect(await dialog().findByRole('alert')).toBeInTheDocument();
    expect(window.location.pathname).toBe(`${PAGE}/${ADJUSTMENTS}/d1`);
  });

  it('is still possible after the opening balances were closed', async () => {
    server.document = opening;
    closed = true;
    api.on(`DELETE ${API}/${OPENING}/d1`, () => ({ status: 204 }));
    openAs(`${PAGE}/${OPENING}/d1`, { permissions: owner });
    await screen.findByRole('button', { name: 'Discard the draft' });
    await discard();
    await waitFor(() => expect(api.sent(`DELETE ${API}/${OPENING}/d1`)).toHaveLength(1));
  });

  it('is offered neither for a submitted document nor without the permission to create one', async () => {
    server.document = pending;
    const app = openAs(`${PAGE}/${ADJUSTMENTS}/d1`, { permissions: keeper });
    expect(await screen.findByRole('heading', { name: pending.number! })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Discard the draft' })).not.toBeInTheDocument();
    app.unmount();
    server.document = draft;
    openAs(`${PAGE}/${ADJUSTMENTS}/d1`, { permissions: ['inventory.movements.read'] });
    expect(await screen.findByRole('heading', { name: /^Draft/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Discard the draft' })).not.toBeInTheDocument();
  });
});

describe('approval', () => {
  const APPROVE = `POST ${API}/${ADJUSTMENTS}/d1/approve`;
  const REJECT = `POST ${API}/${ADJUSTMENTS}/d1/reject`;
  const openPending = async (changes: Partial<StockDocument> = {}, permissions = manager) => {
    server.document = { ...pending, ...changes };
    openAs(`${PAGE}/${ADJUSTMENTS}/d1`, { permissions });
    await screen.findByRole('heading', { name: pending.number! });
  };

  // US-04-12-AC1
  it('posts the document of somebody else', async () => {
    await openPending();
    expect(screen.getByText('EGP 2,400.00')).toBeInTheDocument();
    api.on(APPROVE, () => {
      server.document = { ...posted, approvedAt: '2026-12-24T11:00:00Z', approvedBy: 'u1' };
      return { body: server.document };
    });
    await userEvent.click(button('Approve'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and post' }));
    expect(await screen.findByText(/Approved and posted/)).toBeInTheDocument();
    expect(api.sent(APPROVE)[0].headers.get('Idempotency-Key')).toBeTruthy();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  // US-04-12-AC2, BR-G-28
  it.each([['submitted', { submittedBy: 'u1' }], ['created', { createdBy: 'u1' }], ['edited', { editedBy: ['u3', 'u1'] }]])('is not offered to the person who %s the document', async (_, changes) => {
    await openPending(changes);
    expect(screen.getByText(/another person has to approve or reject it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reject' })).not.toBeInTheDocument();
  });

  // US-04-12-AC3
  it('rejects with a reason of at least 10 characters', async () => {
    await openPending();
    await userEvent.click(button('Reject'));
    await userEvent.type(dialog().getByLabelText('Reason'), 'no');
    await userEvent.click(dialog().getByRole('button', { name: 'Reject' }));
    expect(await dialog().findByText('Give a reason of 10 to 500 characters.')).toBeInTheDocument();
    expect(api.sent(REJECT)).toHaveLength(0);
    api.on(REJECT, () => {
      server.document = { ...pending, status: 'Rejected', rejectedAt: '2026-12-24T11:00:00Z', rejectedBy: 'u1', rejectionReason: 'no loss; recount shelf 4' };
      return { body: server.document };
    });
    await userEvent.type(dialog().getByLabelText('Reason'), ' loss; recount shelf 4');
    await userEvent.click(dialog().getByRole('button', { name: 'Reject' }));
    expect(await screen.findByText('no loss; recount shelf 4')).toBeInTheDocument();
    expect(api.sent(REJECT)[0].body).toEqual({ reason: 'no loss; recount shelf 4' });
    expect(api.sent(REJECT)[0].headers.get('If-Match')).toBe('1');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: pending.number! })).toBeInTheDocument(); // the number stays
  });

  // US-04-12-AC4, US-04-12-AC5
  it('says what is missing in stock now, and opens the newest version when another manager was faster', async () => {
    await openPending();
    api.on(APPROVE, () => ({ status: 409, body: { code: 'INVENTORY.INSUFFICIENT_STOCK', shortages: [{ batchId: 'x1', requested: 5, sellable: 3 }] } }));
    await userEvent.click(button('Approve'));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and post' }));
    expect(await dialog().findByText('Units in the document: 5. Available: 3.')).toBeInTheDocument();
    expect(dialog().getByText(/Panadol Extra · A1 · 05\/2028/)).toBeInTheDocument();
    api.on(APPROVE, () => ({ status: 409, body: { code: 'INVENTORY.INVALID_STATE_TRANSITION' } }));
    await userEvent.click(dialog().getByRole('button', { name: 'Approve and post' }));
    server.document = posted;
    await userEvent.click(await dialog().findByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });

  // US-04-12-AC6
  it('needs the permission of its own kind of document', async () => {
    await openPending({}, [...keeper, `${I}write-offs.approve`]);
    expect(screen.getByText(/Waits for the approval/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
  });
});

describe('write-offs', () => {
  const expired: StockDocument = { ...draft, type: 'WriteOff', writeOffType: 'Expired', createdBy: 'u1', lines: [{ ...line, expiryDate: '2026-11-30', quantity: 6, reasonCode: null }] };

  // US-04-13-AC1
  it('of damaged stock need a note in every line', async () => {
    openAs(`${PAGE}/${WRITE_OFFS}/new`, { permissions: keeper });
    await scan();
    await userEvent.click(await screen.findByRole('button', { name: /^Choose batch A1/ }));
    expect(screen.queryByRole('button', { name: 'Batch not in the list' })).not.toBeInTheDocument();
    await userEvent.type(lineOf(1).getByLabelText('Units'), '5');
    await userEvent.click(button('Save the draft'));
    await waitFor(() => expect(lineOf(1).getByLabelText('Note or reason')).toHaveAccessibleDescription(/10 to 500/));
    await userEvent.type(lineOf(1).getByLabelText('Note or reason'), 'Broken vials during delivery');
    await userEvent.click(button('Save the draft'));
    await screen.findByText(/The draft is saved/);
    expect(lastBody(`POST ${API}/${WRITE_OFFS}`)).toEqual({ type: 'Damaged', note: '', lines: [{ batchId: 'x1', quantity: 5, note: 'Broken vials during delivery' }] });
  });

  // US-04-13-AC2
  it('of expired stock offer only expired batches and show in the line when one is not', async () => {
    server.document = expired;
    await open(WRITE_OFFS, keeper);
    await scan();
    await screen.findByText('Already in the document');
    expect(api.sent(`GET ${API}/batches`)[0].url.searchParams.get('expiryTo')).toMatch(/^\d{4}-\d\d-\d\d$/);
    await userEvent.type(lineOf(1).getByLabelText('Units'), '0');
    api.on(`PUT ${API}/${WRITE_OFFS}/d1`, () => ({ status: 422, body: { code: 'INVENTORY.WRITE_OFF_NOT_EXPIRED', batchId: 'x1' } }));
    await userEvent.click(button('Save the draft'));
    expect(await lineOf(1).findByText('This batch has not expired.')).toBeInTheDocument();
  });

  // US-04-13-AC3
  it('are started with all expired stock, or say that there is none', async () => {
    openAs(`${PAGE}/${WRITE_OFFS}`, { permissions: keeper });
    api.on(`POST ${API}/${WRITE_OFFS}/expired-prefill`, () => ({ status: 422, body: { code: 'INVENTORY.NO_EXPIRED_STOCK' } }));
    await userEvent.click(await screen.findByRole('button', { name: 'Write off all expired stock' }));
    expect(await screen.findByText('No expired stock is left.')).toBeInTheDocument();
    server.document = expired;
    api.on(`POST ${API}/${WRITE_OFFS}/expired-prefill`, () => ({ status: 201, body: { ...expired, lines: undefined } }));
    await userEvent.click(button('Write off all expired stock'));
    expect(await screen.findByText(/The draft has all expired stock/)).toBeInTheDocument();
    expect(within(await screen.findByRole('group', { name: /^Line 1:/ })).getByLabelText('Units')).toHaveValue('6');
    expect(lineOf(1).getByLabelText('Note or reason')).toHaveValue('');
  });

  // US-04-13-AC4, US-04-13-AC6
  it('are submitted, and approved by another person with their own permission', async () => {
    server.document = expired;
    await open(WRITE_OFFS, keeper);
    refuse(WRITE_OFFS, 'submit', 409, { code: 'INVENTORY.INSUFFICIENT_STOCK', shortages: [{ batchId: 'x1', requested: 6, sellable: 0 }] });
    await submit('Submit', 'Submit the write-off');
    expect(await screen.findByText('Units in the document: 6. Available: 0.')).toBeInTheDocument();
    api.on(`POST ${API}/${WRITE_OFFS}/d1/submit`, () => {
      server.document = { ...expired, status: 'PendingApproval', number: 'CAI01-WOF-2026-000001', submittedBy: 'u1', submittedAt: '2026-12-24T09:00:00Z' };
      return { body: server.document };
    });
    await submit('Submit', 'Submit the write-off');
    expect(await screen.findByText(/Waits for the approval of a second person/)).toBeInTheDocument();
    expect(api.sent(`POST ${API}/${WRITE_OFFS}/d1/submit`)).toHaveLength(2);
  });

  // US-04-13-AC7
  it('are not open to a cashier', async () => {
    openAs(`${PAGE}/${WRITE_OFFS}`, { permissions: ['sales.pos.sell'] });
    expect(await screen.findByText(/do not have permission/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Write-offs' })).not.toBeInTheDocument();
  });
});

describe('lists', () => {
  it('filter by status in the address and show no value for a draft', async () => {
    api.on(`GET ${API}/${ADJUSTMENTS}`, () => ({ body: page([pending, { ...draft, id: 'd2' }]) }));
    openAs(`${PAGE}/${ADJUSTMENTS}`, { permissions: keeper });
    const rows = within(await screen.findByRole('table', { name: 'Stock adjustments' })).getAllByRole('row');
    expect(rows[1]).toHaveTextContent('EGP 2,400.00');
    expect(rows[2]).toHaveTextContent('After submitting');
    expect(rows[2]).not.toHaveTextContent('EGP');
    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Waiting for approval');
    await waitFor(() => expect(api.sent(`GET ${API}/${ADJUSTMENTS}`).at(-1)!.url.searchParams.get('status')).toBe('PendingApproval'));
  });
});

// US-10-23: accessibility.test.tsx looks at the pages that need no data; these have some.
describe.each(['ar', 'en'] as const)('accessibility in %s', (language) => {
  beforeEach(() => void vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null));
  const cases: [string, string, StockDocument][] = [
    ['a draft opening balance', `${OPENING}/d1`, opening], ['a draft adjustment', `${ADJUSTMENTS}/d1`, draft], ['a pending adjustment', `${ADJUSTMENTS}/d1`, pending], ['the lists', OPENING, posted], ['the import', `${OPENING}/import`, opening],
  ];
  it.each(cases)('%s has no violation', async (_, path, document_) => {
    server.document = document_;
    openAs(`${PAGE}/${path}`, { permissions: owner }, language);
    await screen.findByRole('heading', { level: 1 });
    await screen.findAllByRole(path.endsWith('d1') && document_.status === 'Draft' ? 'group' : 'table');
    const result = await axe.run(document, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'], rules: { 'color-contrast': { enabled: false } } });
    expect(result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.html).join(' ')}`)).toEqual([]);
  });
});
