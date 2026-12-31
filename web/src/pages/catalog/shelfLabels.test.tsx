import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { ShelfLabelData } from './ShelfLabelsPage';

stubApi();

const PATH = '/branches/b1/catalog/shelf-labels';
const PAGE = '/b/b1/catalog/shelf-labels';
const read = { permissions: ['catalog.medicines.read'] };
const label = (id: string, nameEn: string, barcode: string | null): ShelfLabelData => ({
  medicineId: id, copies: 1, tradeNameEn: nameEn, tradeNameAr: 'بنادول', strengthText: '500 mg', dosageForm: { en: 'Tablet', ar: 'قرص' }, packPrice: 70.5, barcode,
});

beforeEach(() => {
  const item = (id: string, tradeNameEn: string) => ({ id, code: id, tradeNameEn, tradeNameAr: null, strengthText: null, dosageForm: { en: 'Tablet', ar: null } });
  api.on('GET /catalog/medicines/search', ({ url }) => ({ body: { items: url.searchParams.get('q')!.startsWith('pan') ? [item('m1', 'Panadol')] : [item('m2', 'Augmentin')] } }));
  api.on('GET /catalog/medicines/m1', () => ({ body: item('m1', 'Panadol') }));
});

async function add(text: string, name: RegExp) {
  await userEvent.type(screen.getByRole('combobox', { name: 'Add a medicine' }), text);
  await userEvent.click(await screen.findByRole('option', { name }));
}

// US-03-18-AC1, AC2, TS-03-094, TS-03-095
it('shows what the server answers and prints every copy in the chosen size', async () => {
  api.on(`POST ${PATH}`, () => ({ body: { template: '38x25', printDate: '2026-12-30', labels: [{ ...label('m1', 'Panadol', '5901234123457'), copies: 3 }, label('m2', 'Augmentin', 'PH-0099')] } }));
  const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
  openAs(PAGE, read);
  expect(await screen.findByText('Add the medicines you want to print.')).toBeInTheDocument();
  await add('pan', /Panadol/);
  await add('aug', /Augmentin/);
  const copies = screen.getByRole('textbox', { name: /^Copies of Panadol/ });
  await userEvent.clear(copies);
  await userEvent.type(copies, '٣');
  await userEvent.selectOptions(screen.getByLabelText('Label size'), '38 × 25 mm');
  await userEvent.click(screen.getByRole('button', { name: 'Show the labels' }));

  const preview = await screen.findByRole('region', { name: 'Preview' });
  expect(api.sent(`POST ${PATH}`)[0].body).toEqual({ template: '38x25', items: [{ medicineId: 'm1', copies: 3 }, { medicineId: 'm2', copies: 1 }] });
  const labels = [...preview.querySelectorAll<HTMLElement>('.label')];
  expect(labels).toHaveLength(4);
  expect(labels[0].style.width).toBe('38mm');
  for (const text of ['Panadol', 'بنادول', '500 mg', 'Tablet', '70.50', '30/12/2026']) expect(labels[0]).toHaveTextContent(text);
  expect(within(labels[0]).getByRole('img', { name: 'EAN-13 5901234123457' })).toBeInTheDocument();
  expect(within(labels[3]).getByRole('img', { name: 'Code 128 PH-0099' })).toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Print 4 labels' }));
  expect(print).toHaveBeenCalledOnce();
  window.dispatchEvent(new Event('afterprint'));

  // Labels that are not what was chosen any more disappear.
  await userEvent.click(screen.getByRole('button', { name: /^Remove Augmentin/ }));
  expect(screen.queryByRole('region', { name: 'Preview' })).not.toBeInTheDocument();
});

// US-03-18-AC3, TS-03-096
it('starts with the medicine it was opened for, and names an inactive one', async () => {
  api.on(`POST ${PATH}`, () => ({ status: 422, body: { code: 'CATALOG.MEDICINE_INACTIVE', medicineIds: ['m1'] } }));
  openAs(`${PAGE}?medicine=m1`, read);
  await userEvent.click(await screen.findByRole('button', { name: /^Remove Panadol/ }));
  await add('pan', /Panadol/);
  await userEvent.click(screen.getByRole('button', { name: 'Show the labels' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('The medicine is inactive.');
  expect(screen.getByText(/Remove the inactive medicines: Panadol/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Print/ })).not.toBeInTheDocument();

  api.on(`POST ${PATH}`, () => ({ body: { template: '50x30', printDate: '2026-12-30', labels: [label('m1', 'Panadol', null)] } }));
  await userEvent.click(screen.getByRole('button', { name: 'Show the labels' }));
  expect(await screen.findByText(/have no barcode.*Panadol/)).toBeInTheDocument();
  await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
});
