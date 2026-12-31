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
    await userEvent.click(screen.getByRole('button', { name: 'Choose the supplier of Cataflam' }));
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

describe('suppliers compared', () => {
  // US-05-23-AC1, AC2, TS-05-097, TS-05-098
  it('shows the rates with what they are made of, and a dash without a base', async () => {
    const figures = { supplier: united, receiptCount: 2, datedOrders: 2, onTimeOrders: 1, onTimePercent: 50, orderedPacks: 20, receivedPacks: 18, fillRatePercent: 90, priceVariancePercent: -1.5, returnRatePercent: 5 };
    api.on('GET /branches/b1/supplier-performance', () => ({
      body: { from: '2025-12-30', to: '2026-12-29', items: [figures, { ...figures, supplier: ibnsina, datedOrders: 0, onTimeOrders: 0, onTimePercent: null, orderedPacks: 0, receivedPacks: 0, fillRatePercent: null, priceVariancePercent: null, returnRatePercent: 0 }] },
    }));
    openAs('/b/b1/procurement/supplier-performance?from=2026-01-01', keeper);
    const cells = (name: string) => screen.getByText(name).closest('tr')!.textContent;
    expect(await screen.findByRole('link', { name: 'United' })).toHaveAttribute('href', '/suppliers/s1');
    expect(cells('United')).toBe('United250%1 of 290%18 of 20-1.5%5%');
    expect(cells('Ibnsina')).toBe('Ibnsina2———0%');
    expect(screen.getByText('From 30/12/2025 to 29/12/2026')).toBeInTheDocument();
    expect(api.sent('GET /branches/b1/supplier-performance')[0].url.searchParams.get('from')).toBe('2026-01-01');
  });

  // US-05-24-AC1, AC2, TS-05-101, TS-05-102
  it('compares the prices of a chosen medicine', async () => {
    const price = { lastPackPrice: 120, lowestPackPrice: 100, highestPackPrice: 120, averagePackPrice: 113.33, unitCost: 11.3333, bonusRatio: 0.1, paidPacks: 30, bonusPacks: 3, receiptCount: 2 };
    let items: unknown[] = [{ supplier: united, price }];
    api.on('GET /catalog/medicines/m1', () => ({ body: { id: 'm1', tradeNameEn: 'Panadol', tradeNameAr: null } }));
    api.on('GET /medicines/m1/supplier-prices', () => ({ body: { from: '2025-12-30', to: '2026-12-29', items } }));
    const { unmount } = openAs('/b/b1/procurement/supplier-prices', keeper);
    expect(await screen.findByText('Choose a medicine.')).toBeInTheDocument();
    unmount();
    openAs('/b/b1/procurement/supplier-prices?medicineId=m1', keeper);
    const row = (await screen.findByText('United')).closest('tr')!;
    for (const text of ['11.3333', '113.33', '100.00', '120.00', '10%', '30 + bonus 3']) expect(row).toHaveTextContent(text);
    expect(api.sent('GET /medicines/m1/supplier-prices')[0].url.searchParams.get('branchId')).toBe('b1');
    items = [];
    await userEvent.type(screen.getByLabelText('To'), '2026-01-31');
    expect(await screen.findByText('This medicine was not bought in this period.')).toBeInTheDocument();
  });
});
