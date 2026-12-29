import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Suggestion } from './purchasing';

stubApi();

const reader = { permissions: ['procurement.purchase-orders.read'] };
const keeper = { permissions: ['procurement.purchase-orders.read', 'procurement.purchase-orders.create', 'procurement.suppliers.read', 'catalog.costs.read'] };
const supplier = (id: string, nameEn: string, status: 'Active' | 'Inactive' = 'Active') => ({ id, code: id, nameAr: null, nameEn, status });
const [united, ibnsina] = [supplier('s1', 'United'), supplier('s2', 'Ibnsina')];

describe('what to order (US-05-22)', () => {
  const PATH = '/branches/b1/purchase-suggestions';
  const PAGE = '/b/b1/procurement/suggestions';
  const suggestion = (id: string, name: string, more: Partial<Suggestion> = {}): Suggestion => ({
    medicine: { id, code: id, tradeNameEn: name, tradeNameAr: null, strengthText: null, packSize: 10 }, sellable: 30, onOrder: 20, minQuantity: 60, maxQuantity: 120, suggestedPacks: 7, waitingPacks: 0, supplier: united, lowSince: null, lastUnitCostPerPack: 46.364, ...more,
  });
  const row = (name: string) => within(screen.getByText(name).closest('tr')!);
  const lines = () => (api.sent(`POST ${PATH}/create-orders`).at(-1)!.body as { lines: unknown[] }).lines;

  beforeEach(() => {
    api.on(`GET ${PATH}`, () => ({
      body: { items: [suggestion('m1', 'Panadol', { lowSince: '2026-12-29T08:00:00Z' }), suggestion('m2', 'Augmentin', { waitingPacks: 5 }), suggestion('m3', 'Cataflam', { supplier: null, lastUnitCostPerPack: undefined }), suggestion('m4', 'Brufen', { supplier: supplier('s9', 'Old', 'Inactive') })] },
    }));
    api.on('GET /suppliers', () => ({ body: { items: [ibnsina], page: 1, pageSize: 20, totalCount: 1 } }));
  });

  // US-05-22-AC1, TS-05-093
  it('orders the chosen medicines from their suppliers and links the drafts', async () => {
    api.on(`POST ${PATH}/create-orders`, () => ({ status: 201, body: { items: [{ id: 'o1', number: 'CAI01-PO-2026-000001', supplier: united, lineCount: 1, totalAmount: 324.55 }, { id: 'o2', number: 'CAI01-PO-2026-000002', supplier: ibnsina, lineCount: 1, totalAmount: 20 }] } }));
    openAs(PAGE, keeper);
    expect(await screen.findByRole('checkbox', { name: 'Order Panadol' })).toBeChecked();
    expect(row('Panadol').getByText('Low stock')).toBeInTheDocument();
    expect(row('Augmentin').getByText('In an order without approval: 5')).toBeInTheDocument();
    for (const name of ['Augmentin', 'Cataflam', 'Brufen']) expect(screen.getByRole('checkbox', { name: `Order ${name}` })).not.toBeChecked();
    expect(row('Cataflam').getByText('No supplier yet')).toBeInTheDocument();
    expect(row('Brufen').getByText('Old is inactive')).toBeInTheDocument();

    const packs = screen.getByRole('textbox', { name: 'Packs of Panadol' });
    await userEvent.clear(packs);
    await userEvent.type(packs, '٨');
    await userEvent.click(screen.getByRole('button', { name: 'Supplier of Cataflam' }));
    await userEvent.type(within(screen.getByRole('dialog')).getByRole('combobox', { name: 'Supplier' }), 'ibn');
    await userEvent.click(await screen.findByRole('option', { name: 'Ibnsina' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Cost per pack of Cataflam' }), '20');
    expect(screen.getByText('Medicines: 2. Suppliers: 2')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Create draft orders' }));

    expect(await screen.findByRole('link', { name: 'CAI01-PO-2026-000002' })).toHaveAttribute('href', '/b/b1/procurement/purchase-orders/o2');
    expect(lines()).toEqual([
      { medicineId: 'm1', supplierId: 's1', orderedPacks: 8, expectedUnitCostPerPack: '46.364' },
      { medicineId: 'm3', supplierId: 's2', orderedPacks: 7, expectedUnitCostPerPack: '20' },
    ]);
    expect(api.sent(`POST ${PATH}/create-orders`)[0].headers.get('Idempotency-Key')).toBeTruthy();
    await waitFor(() => expect(api.sent(`GET ${PATH}`)).toHaveLength(2)); // the list is read again
  });

  // US-05-22-AC2, TS-05-094
  it('names the medicine that is refused and repeats an unchanged request with the same key', async () => {
    api.on(`POST ${PATH}/create-orders`, () => ({ status: 409, body: { code: 'PROCUREMENT.MEDICINE_NOT_SUGGESTED', errors: { 'lines[0].medicineId': ['PROCUREMENT.MEDICINE_NOT_SUGGESTED'] } } }));
    openAs(PAGE, keeper);
    const send = await screen.findByRole('button', { name: 'Create draft orders' });
    await userEvent.click(send);
    expect(await screen.findByRole('alert')).toHaveTextContent('Panadol: This medicine does not need to be ordered any more.');
    await userEvent.click(send);
    await waitFor(() => expect(api.sent(`POST ${PATH}/create-orders`)).toHaveLength(2));
    const [first, second] = api.sent(`POST ${PATH}/create-orders`).map((r) => r.headers.get('Idempotency-Key'));
    expect(second).toBe(first);
    await userEvent.click(screen.getByRole('checkbox', { name: 'Order Panadol' }));
    expect(send).toBeDisabled();
  });

  // US-05-22-AC3
  it('can only be read without the permission to create orders', async () => {
    openAs(PAGE, reader, 'ar');
    expect(await screen.findByText('Panadol')).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'إنشاء أوامر شراء' })).not.toBeInTheDocument();
    expect(row('Panadol').getByText('United')).toBeInTheDocument();
  });
});
