import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { ImportJob, ImportRow } from './medicineImport';

stubApi();

/** The fields of an upload beside the file. */
const fieldsOf = (body: unknown) => Object.fromEntries([...(body as FormData)].filter(([name]) => name !== 'file'));

const POST = 'POST /catalog/imports';
const owner = { allBranches: true, permissions: ['catalog.medicines.read', 'catalog.medicines.create', 'catalog.medicines.import', 'inventory.opening-balances.manage'] };
const job = (id: string, dryRun: boolean, counts: ImportJob['counts'], more: Partial<ImportJob> = {}): ImportJob => ({ id, dryRun, status: counts.error > 0 ? 'CompletedWithErrors' : 'Completed', totalRows: counts.create + counts.update + counts.unchanged + counts.error, counts, newReferenceData: [], unitPriceStays: 0, ...more });
const row = (r: Partial<ImportRow>): ImportRow => ({ row: 2, outcome: 'Create', medicineId: null, code: null, name: 'Panadol', errors: [], changes: [], ...r });

/** Answers the uploads one after the other, and the rows of every report. */
function serve(answers: (ImportJob | { status: number; body: unknown })[], rows: ImportRow[] = [row({})]) {
  api.on(POST, () => {
    const next = answers.shift()!;
    return 'body' in next ? next : { status: 202, body: next };
  });
  for (const id of ['p1', 'p2', 'd1']) api.on(`GET /catalog/imports/${id}/rows`, () => ({ body: { items: rows, page: 1, pageSize: 25, totalCount: rows.length } }));
}
const open = (language: 'ar' | 'en' = 'en') => openAs('/catalog/medicines/import', owner, language);
const choose = async (text = 'code', name = 'medicines.csv') => userEvent.upload(await screen.findByLabelText(/^Choose the/), new File([text], name, { type: 'text/csv' }));
const button = (name: string | RegExp) => screen.getByRole('button', { name });

describe('import of medicines', () => {
  it('is reached from the list by those who may import', async () => {
    api.on('GET /catalog/medicines', () => ({ body: { items: [], page: 1, pageSize: 25, totalCount: 0 } }));
    const page = openAs('/catalog/medicines', owner);
    expect(await screen.findByRole('link', { name: 'Import from a file' })).toHaveAttribute('href', '/catalog/medicines/import');
    page.unmount();
    openAs('/catalog/medicines', { permissions: ['catalog.medicines.read', 'catalog.medicines.create'] });
    expect(await screen.findByRole('link', { name: 'Add a medicine' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Import from a file' })).not.toBeInTheDocument();
  });

  // US-03-14-AC2, US-03-15-AC1
  it('shows what will happen, and imports after a confirmation', async () => {
    serve([job('p1', true, { create: 1200, update: 1, unchanged: 3, error: 0 }, { newReferenceData: [{ kind: 'category', name: 'Medicines > Painkillers' }] }), job('d1', false, { create: 1200, update: 1, unchanged: 3, error: 0 })], [
      row({ row: 2 }), row({ row: 3, outcome: 'Update', name: 'Brufen', medicineId: 'm7', code: 'MED-000007', changes: [{ column: 'sellingPrice', from: '50', to: '55.5', unitPriceStays: null }, { column: 'tradeNameAr', from: null, to: 'بروفين', unitPriceStays: null }] }),
    ]);
    open();
    await choose();
    expect(await screen.findByText('Nothing has been changed yet.')).toBeInTheDocument();
    expect(screen.getByText('Medicines > Painkillers')).toBeInTheDocument();
    const rows = within(await screen.findByRole('table', { name: 'Rows of the file' })).getAllByRole('row').slice(1);
    expect(rows.map((r) => r.textContent)).toEqual(['2PanadolNew', '3BrufenMED-000007ChangessellingPrice: from 50 to 55.5tradeNameAr: بروفين']);
    expect(within(rows[1]).getByRole('link', { name: 'Brufen' })).toHaveAttribute('href', '/catalog/medicines/m7');

    await userEvent.click(button('Import the medicines (1,201)'));
    expect(api.sent(POST)).toHaveLength(1);
    expect(screen.getByRole('dialog')).toHaveTextContent('New medicines: 1,200. Medicines that change: 1.');
    await userEvent.click(button('Import now'));
    expect(await screen.findByText('The import is complete. Added: 1,200. Changed: 1. Without changes: 3.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Next: enter the first stock' })).toHaveAttribute('href', '/b/b1/inventory/opening-balances');
    const [preview, real] = api.sent(POST);
    expect(fieldsOf(preview.body)).toEqual({ matchBy: 'Barcode', createMissingReferenceData: 'false', confirmDuplicates: 'false', confirmLargePriceChanges: 'false', dryRun: 'true', mode: 'AllOrNothing' });
    expect(fieldsOf(real.body)).toMatchObject({ dryRun: 'false', mode: 'AllOrNothing' });
    expect(real.headers.get('Idempotency-Key')).not.toBe(preview.headers.get('Idempotency-Key'));
  });

  // SPEC-03 §8.6, decision R-8
  it('notes a price of one unit that stays, and finds such rows in a large file', async () => {
    serve([job('p1', true, { create: 0, update: 5000, unchanged: 0, error: 1 }, { unitPriceStays: 1200 })], [row({ row: 3, outcome: 'Update', name: 'Brufen', changes: [{ column: 'sellingPrice', from: '50', to: '55.5', unitPriceStays: '3.25' }] })]);
    open();
    await choose();
    expect(await screen.findByText(/^Rows with a new pack price where the price of one unit stays: 1,200\./)).toBeInTheDocument();
    expect(within(await screen.findByRole('table', { name: 'Rows of the file' })).getAllByRole('row')[1]).toHaveTextContent('sellingPrice: from 50 to 55.5The price of one unit stays 3.25.');
    await userEvent.click(button('Show these rows'));
    expect(screen.getByLabelText('Show')).toHaveDisplayValue('Unit price stays (1,200)');
    await waitFor(() => expect(Object.fromEntries(api.sent('GET /catalog/imports/p1/rows').at(-1)!.url.searchParams)).toEqual({ unitPriceStays: 'true', page: '1', pageSize: '25' }));
    expect(button('Import only the correct medicines (5,000)')).toBeEnabled();
  });

  it('says nothing about unit prices when none stays', async () => {
    serve([job('p1', true, { create: 1, update: 0, unchanged: 0, error: 0 })]);
    open();
    await choose();
    await screen.findByRole('table', { name: 'Rows of the file' });
    expect(screen.queryByText(/price of one unit stays/)).not.toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /^Unit price stays/ })).not.toBeInTheDocument();
  });

  // US-03-14-AC2, US-03-14-AC3: every reason is a sentence, and says what to do on this page
  it('explains every error with its row, column and value', async () => {
    const problem = (column: string, code: string, value: string | null = null, more = {}) => ({ column, code, value, otherRow: null, medicine: null, ...more });
    serve([job('p1', true, { create: 1, update: 0, unchanged: 0, error: 3 })], [
      row({ row: 4, outcome: 'Error', errors: [problem('sellingPrice', 'CATALOG.IMPORT_NUMBER_INVALID', '12,50'), problem('category', 'CATALOG.REFERENCE_DATA_NOT_FOUND', 'Painkilers')] }),
      row({ row: 5, outcome: 'Error', name: null, errors: [problem('', 'CATALOG.IMPORT_COLUMN_COUNT')] }),
      row({ row: 1200, outcome: 'Error', errors: [problem('barcodes', 'CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE', '6221155020103', { otherRow: 7 }), problem('tradeNameEn', 'CATALOG.POSSIBLE_DUPLICATE', 'Panadol', { medicine: 'MED-000001' })] }),
    ]);
    open();
    await choose();
    const rows = within(await screen.findByRole('table', { name: 'Rows of the file' })).getAllByRole('row').slice(1);
    expect(rows[0]).toHaveTextContent('sellingPrice: Write only a number, with a point for decimals such as 12.50; without commas, spaces or a currency. A number of units has no decimals.In the file: 12,50');
    expect(rows[0]).toHaveTextContent('category: This name is not in the system. Correct the spelling, or tick “Add the categories, manufacturers…” above.In the file: Painkilers');
    expect(rows[1]).toHaveTextContent('5ErrorThe row has more cells than the file has columns');
    expect(rows[2]).toHaveTextContent(/^1,200.*Keep one of them\. \(row 7\)In the file: 6221155020103.*\(MED-000001\)/);
    expect(api.sent('GET /catalog/imports/p1/rows')[0].url.searchParams.get('outcome')).toBe('Error');
    await userEvent.selectOptions(screen.getByLabelText('Show'), 'New (1)');
    await waitFor(() => expect(api.sent('GET /catalog/imports/p1/rows').at(-1)!.url.searchParams.get('outcome')).toBe('Create'));
  });

  // US-03-15-AC2
  it('leaves wrong rows out only when the user says so', async () => {
    serve([job('p1', true, { create: 2, update: 0, unchanged: 0, error: 1 }), job('d1', false, { create: 2, update: 0, unchanged: 0, error: 1 })]);
    open();
    await choose();
    await userEvent.click(await screen.findByRole('button', { name: 'Import only the correct medicines (2)' }));
    expect(screen.getByRole('dialog')).toHaveTextContent('Rows that are left out because of errors: 1.');
    await userEvent.click(button('Import now'));
    expect(await screen.findByText(/^Rows left out because of errors: 1\./)).toBeInTheDocument();
    expect(fieldsOf(api.sent(POST)[1].body)).toMatchObject({ mode: 'SkipInvalid', dryRun: 'false' });
  });

  // US-03-15-AC3
  it('repeats an interrupted import with the same key', async () => {
    serve([job('p1', true, { create: 1, update: 0, unchanged: 0, error: 0 }), { status: 409, body: { code: 'CATALOG.IMPORT_IN_PROGRESS' } }, job('d1', false, { create: 1, update: 0, unchanged: 0, error: 0 })]);
    open();
    await choose();
    await userEvent.click(await screen.findByRole('button', { name: 'Import the medicines (1)' }));
    await userEvent.click(button('Import now'));
    expect(await within(screen.getByRole('dialog')).findByRole('alert')).toHaveTextContent('Another import is running');
    await userEvent.click(button('Import now'));
    expect(await screen.findByText(/^The import is complete/)).toBeInTheDocument();
    const [, first, second] = api.sent(POST);
    expect(second.headers.get('Idempotency-Key')).toBe(first.headers.get('Idempotency-Key'));
  });

  // US-03-15-AC3
  it('says that an import failed also after its dialog was closed', async () => {
    let answer = () => {};
    serve([job('p1', true, { create: 1, update: 0, unchanged: 0, error: 0 }), { status: 409, body: { code: 'CATALOG.IMPORT_IN_PROGRESS' } }]);
    open();
    await choose();
    await userEvent.click(await screen.findByRole('button', { name: 'Import the medicines (1)' }));
    api.uploadsWaitFor = new Promise((resolve) => (answer = resolve));
    await userEvent.click(button('Import now'));
    await userEvent.click(button('Cancel'));
    expect(button('Import the medicines (1)')).toBeDisabled();
    answer();
    expect(await screen.findByRole('alert')).toHaveTextContent('Another import is running');
    expect(button('Import the medicines (1)')).toBeEnabled();
  });

  // US-03-15-AC2: somebody changed the catalog between the preview and the import
  it('shows the new report when the import found errors', async () => {
    serve([job('p1', true, { create: 1, update: 0, unchanged: 0, error: 0 }), { status: 422, body: { code: 'CATALOG.IMPORT_HAS_ERRORS', jobId: 'p2' } }]);
    api.on('GET /catalog/imports/p2', () => ({ body: job('p2', false, { create: 0, update: 0, unchanged: 0, error: 1 }, { status: 'Failed' }) }));
    open();
    await choose();
    await userEvent.click(await screen.findByRole('button', { name: 'Import the medicines (1)' }));
    await userEvent.click(button('Import now'));
    expect(await screen.findByText('Some rows have errors now, so nothing was imported. See the new report.')).toBeInTheDocument();
    expect(screen.getByText('Nothing has been changed yet.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(await screen.findByRole('option', { name: 'Errors (1)' })).toBeInTheDocument();
  });

  it('checks the file again when a choice changes', async () => {
    serve([job('p1', true, { create: 0, update: 0, unchanged: 0, error: 1 }), job('p2', true, { create: 1, update: 0, unchanged: 0, error: 0 })]);
    open();
    await choose();
    await screen.findByText('Nothing has been changed yet.');
    await userEvent.click(screen.getByLabelText(/^Add the categories, manufacturers/));
    expect(await screen.findByRole('button', { name: 'Import the medicines (1)' })).toBeInTheDocument();
    expect(fieldsOf(api.sent(POST)[1].body)).toMatchObject({ createMissingReferenceData: 'true', dryRun: 'true' });
  });

  // US-03-14-AC2, VR-03-026
  it.each([
    [{ reason: 'missingColumn', column: 'category' }, 'The column “category” is missing. The first row must have the names of the columns, as in the template.'],
    [{ reason: 'notCsv' }, /^This is not a CSV file in UTF-8/],
  ])('says why a file cannot be read: %o', async (details, text) => {
    serve([{ status: 400, body: { code: 'CATALOG.IMPORT_FILE_INVALID', ...details } }]);
    open();
    await choose('x', 'مخزون.xlsx');
    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(screen.getByText('مخزون.xlsx')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('The file cannot be read.');
  });

  it('does not send a file that is too large', async () => {
    open();
    await choose('x'.repeat(10 * 1024 * 1024 + 1));
    expect(await screen.findByRole('alert')).toHaveTextContent('larger than 10 MB');
    expect(api.sent(POST)).toHaveLength(0);
  });
});

// US-10-23
describe.each(['ar', 'en'] as const)('accessibility in %s', (language) => {
  beforeEach(() => void vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null));
  it('a preview with errors has no violation', async () => {
    serve([job('p1', true, { create: 1, update: 1, unchanged: 0, error: 1 }, { newReferenceData: [{ kind: 'manufacturer', name: 'GSK' }], unitPriceStays: 1 })], [row({ outcome: 'Error', errors: [{ column: 'code', code: 'CATALOG.CODE_INVALID', value: 'ا', otherRow: null, medicine: null }] })]);
    open(language);
    await waitFor(() => expect(document.querySelector('input[type=file]')).toBeInTheDocument());
    await userEvent.upload(document.querySelector<HTMLInputElement>('input[type=file]')!, new File(['x'], 'a.csv', { type: 'text/csv' }));
    await waitFor(() => expect(screen.getAllByRole('table')).toHaveLength(2));
    const result = await axe.run(document, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'], rules: { 'color-contrast': { enabled: false } } });
    expect(result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.html).join(' ')}`)).toEqual([]);
  });
});
