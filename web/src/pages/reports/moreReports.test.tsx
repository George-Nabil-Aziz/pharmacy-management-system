import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { api, me, openAs, stubApi } from '../../test/app';

stubApi();

const API = '/branches/b1/reports';
const PAGE = '/b/b1/reports';
const meta = { report: 'x', businessDate: '2026-11-10', from: '2026-11-09', to: '2026-11-09', currency: 'EGP', dataAsOf: '2026-11-10T08:00:00Z' };
const answer = (items: object[], totals: object) => ({ body: { meta, items, totals, page: 1, pageSize: 25, totalCount: items.length } });
const reader = { permissions: ['reports.sales.read', 'reports.finance.read', 'reports.inventory.read', 'reports.export', 'sales.sales.read'] };
const cells = (row: HTMLElement) => [...(row as HTMLTableRowElement).cells].map((c) => c.textContent.replace(/[\u200e\u200f\u061c]/g, '').trim());
const rows = async (name: string) => within(await screen.findByRole('table', { name })).getAllByRole('row');
const medicine = { id: 'm1', code: 'A1', nameEn: 'Medicine A', nameAr: 'دواء أ' };

// The worked example of SPEC-09 §6.3.
describe('reports of V1.4', () => {
  // US-09-04-AC1, AC2
  it('sales in groups; the payment methods have their own columns', async () => {
    const a = { medicine, quantitySold: 10, quantityPacks: 10, saleCount: 1, grossSales: 500, discounts: 20, salesReturns: 100, netSales: 380, share: 79.17 };
    const cash = { method: 'Cash', received: 480, refunded: 100, net: 380 };
    api.on(`GET ${API}/sales/analysis`, ({ url }) => (url.searchParams.get('groupBy') === 'paymentMethod' ? answer([cash], { received: 594, refunded: 100, net: 494 }) : answer([a], { ...a, medicine: undefined, quantityPacks: undefined, netSales: 480, share: 100 })));
    openAs(`${PAGE}/analysis`, reader);
    const byMedicine = await rows('Sales analysis');
    expect(cells(byMedicine[1]).slice(1)).toEqual(['380.00', '79.17%', '1', '10', '10', '500.00', '20.00', '100.00']);
    expect(cells(byMedicine[2]).slice(1, 3)).toEqual(['480.00', '100%']);
    await userEvent.selectOptions(screen.getByLabelText('One row for each'), 'Payment method');
    await screen.findByRole('columnheader', { name: 'Net received' });
    expect(cells((await rows('Sales analysis'))[1])).toEqual(['Cash', '480.00', '100.00', '380.00']);
  });

  // US-09-06-AC1, AC2
  it('returns with their original sale, items and rate', async () => {
    const total = { quantity: 2, returnAmount: 100, taxReversed: 0, cashRefunded: 100, cardRefunded: 0, pendingInspection: 0, restocked: 100, discarded: 0, returnRatePct: 17.24 };
    const back = { id: 'r1', number: 'RET-1', businessDate: '2026-11-09', saleId: 's1', invoiceNumber: 'INV-1', saleBusinessDate: '2026-11-08', reason: 'Changed mind', completedByName: 'علي', approvedByName: null };
    api.on(`GET ${API}/sales/returns`, () => answer([{ ...total, return: back, items: [{ medicine, quantity: 2, returnAmount: 100, disposition: 'Restocked' }], returnRatePct: null }], total));
    openAs(`${PAGE}/returns`, reader);
    const row = (await rows('Returns report'))[1];
    expect(within(row).getByRole('link', { name: 'INV-1' })).toHaveAttribute('href', '/b/b1/sales/s1');
    expect(row).toHaveTextContent('08/11/2026');
    expect(row).toHaveTextContent('Back on the shelf');
    expect(screen.getByText('17.24%')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('What became of the goods'), 'Discarded');
    await waitFor(() => expect(api.sent(`GET ${API}/sales/returns`).at(-1)!.url.searchParams.get('disposition')).toBe('Discarded'));
  });

  // US-09-17-AC1
  it('tax by rate, with a warning that it is no tax return', async () => {
    const tax = { netSales: 100, returnedNet: 0, taxableBase: 100, taxOnSales: 14, taxReversed: 0, netTaxCollected: 14 };
    api.on(`GET ${API}/tax-summary`, () => answer([{ ...tax, taxCategoryCode: 'VAT14', ratePercent: 14 }], { ...tax, inputTax: [{ ratePercent: 14, net: 125, tax: 17.5 }], inputTaxTotal: 17.5 }));
    openAs(`${PAGE}/tax`, reader, 'ar');
    expect(cells((await rows('ملخص الضريبة'))[1])).toEqual(['VAT14', '14%', '100.00', '0.00', '100.00', '14.00', '0.00', '14.00']);
    expect(screen.getByText(/ليس إقرارًا ضريبيًا/)).toBeInTheDocument();
    expect(screen.getAllByText('17.50')).toHaveLength(2);
  });

  // US-09-11-AC1, US-09-12-AC1, US-09-09-AC1
  it('losses, purchases and changes of the stock value', async () => {
    const loss = { type: 'WriteOffDamaged', medicine, quantity: 1, costValue: 35, loss: { businessDate: '2026-11-09', batchNumber: 'X1', unitCost: 35, documentType: 'WriteOff', documentId: 'w1', documentNumber: 'WO-1' } };
    api.on(`GET ${API}/inventory/losses`, () => answer([loss], { quantity: 1, costValue: 35, types: [{ type: 'WriteOffDamaged', quantity: 1, costValue: 35 }, { type: 'StocktakeVariance', quantity: 0, costValue: 0 }] }));
    const bought = { receivedQuantity: 20, receipts: 240, reversals: 0, supplierReturns: 0, netPurchases: 240 };
    api.on(`GET ${API}/purchases`, () => answer([{ ...bought, supplier: { id: 'p1', code: 'S1', nameAr: 'مورد', nameEn: 'Supplier' } }], bought));
    api.on(`GET ${API}/inventory/roll-forward`, () => answer([{ line: 'Opening', quantity: 400, value: 10000 }, { line: 'Receipt', quantity: 20, value: 240 }, { line: 'Closing', quantity: 420, value: 10240 }], {}));
    openAs(`${PAGE}/losses`, reader);
    expect(cells((await rows('Stock losses'))[1]).slice(3)).toEqual(['X1', 'WO-1', '1', '35.00', '35.00']);
    await userEvent.click(screen.getByRole('link', { name: 'Purchases report' }));
    expect(cells((await rows('Purchases report'))[1])).toEqual(['Supplier', '20', '240.00', '0.00', '0.00', '240.00']);
    await userEvent.click(screen.getByRole('link', { name: 'Changes of the stock value' }));
    expect((await rows('Changes of the stock value')).slice(1).map(cells)).toEqual([['At the start', '400', '10,000.00'], ['Goods received', '20', '240.00'], ['At the end', '420', '10,240.00']]);
  });

  // US-09-09-AC1, OD-09-04
  it('the stock of a day in the past has fewer states', async () => {
    const classes = { sellable: 75, doNotSellWindow: 0, expired: 0, quarantined: 0 };
    api.on(`GET ${API}/inventory/valuation`, () => answer([], { onHand: 6, reserved: 0, value: 75, classes }));
    openAs(`${PAGE}/stock?asOf=2026-08-11`, reader);
    expect(await screen.findByText(/only expired stock is known apart/)).toBeInTheDocument();
    expect(within(screen.getByLabelText('State')).getAllByRole('option').map((o) => o.textContent)).toEqual(['All', 'Sellable', 'Expired']);
    expect(api.sent(`GET ${API}/inventory/valuation`)[0].url.searchParams.get('asOf')).toBe('2026-08-11');
  });
});

const branches = [me.branches[0], { ...me.branches[0], id: 'b2', code: 'ALX02', name: 'فرع الإسكندرية', isDefault: false }];

describe('several branches', () => {
  // US-09-21-AC1, AC3
  it('the operating summary is of one branch or of all, and the comparison lists them', async () => {
    const lines = [{ line: 'netSales', amount: 480 }, { line: 'contributionAfterExpenses', amount: -45 }];
    api.on(`GET ${API}/operating-summary`, () => answer(lines, {}));
    api.on('GET /reports/operating-summary', () => answer([{ line: 'netSales', amount: 999 }], {}));
    const f = { netSales: 480, saleCount: 2, averageBasket: 290, grossProfit: 140, grossMarginPct: 29.17, expenses: 150, writeOffLoss: 35, contributionAfterExpenses: -45, closingInventoryValue: 9865, nearExpiryValue: 0, cashVarianceTotal: -5, share: 100 };
    api.on('GET /reports/branch-comparison', () => answer([{ ...f, branch: branches[0] }], f));
    openAs(`${PAGE}/operating-summary`, { branches, allBranches: true, permissions: [...reader.permissions, 'reports.organization.read'] });
    expect(cells((await rows('Operating summary'))[2])).toEqual(['Left after expenses and losses', '-45.00']);
    await userEvent.click(screen.getByLabelText('All branches together'));
    await waitFor(async () => expect(cells((await rows('Operating summary'))[1])).toEqual(['Net sales', '999.00']));
    await userEvent.click(screen.getByRole('link', { name: 'Comparison of the branches' }));
    expect(cells((await rows('Comparison of the branches'))[1])).toEqual(['الفرع الرئيسي', '480.00', '100%', '2', '290.00', '140.00', '29.17%', '150.00', '35.00', '-45.00', '9,865.00', '0.00', '-5.00']);
  });
});

describe('dashboard', () => {
  const trend = Array.from({ length: 14 }, (_, i) => ({ businessDate: `2026-11-${String(i + 1).padStart(2, '0')}`, netSales: i === 13 ? 480 : i === 12 ? -20 : 0 }));

  // US-09-20-AC1
  it('has the figures of today, their reports, and the last days as bars and as a table', async () => {
    api.on('GET /branches/b1/dashboard', () => ({
      body: {
        businessDate: '2026-11-14', currency: 'EGP', dataAsOf: '2026-11-14T08:00:00Z', sales: { netSales: 480, saleCount: 2, averageBasket: 290, trend }, profit: { grossProfit: 140, grossMarginPct: 29.17 },
        lowStock: { medicineCount: 3 }, expiry: { expired: 12, nearExpiry: 125 }, openCash: { sessionCount: 1, cash: 100, withoutOwn: true },
      },
    }));
    openAs('/', reader);
    expect(await screen.findByRole('link', { name: 'Net sales' })).toHaveAttribute('href', '/b/b1/reports/sales?preset=Today');
    for (const text of ['Margin: 29.17%', 'EGP 125.00', 'Open sessions: 1', 'Without your own drawer, which you still have to count.']) expect(screen.getByText(text, { exact: false })).toBeInTheDocument();
    expect(screen.getByRole('img').getAttribute('aria-label')!.replace(/[\u200e\u200f\u2066-\u2069]/g, '')).toMatch(/Best day 14\/11\/2026: EGP\s480\.00/);
    await userEvent.click(screen.getByText('Show as a table'));
    expect(within(screen.getByRole('table', { name: 'Net sales of the last 14 days' })).getAllByRole('row')).toHaveLength(15);
  });

  // US-09-20-AC3
  it('leaves out what the user may not see', async () => {
    api.on('GET /branches/b1/dashboard', () => ({ body: { businessDate: '2026-11-14', currency: 'EGP', dataAsOf: '2026-11-14T08:00:00Z', lowStock: { medicineCount: 3 }, expiry: { expired: 0, nearExpiry: 0 } } }));
    openAs('/', { permissions: ['reports.inventory.read', 'inventory.stock.read'] });
    expect(await screen.findByText('Medicines below their reorder level')).toBeInTheDocument();
    expect(screen.queryByText('Gross profit')).not.toBeInTheDocument();
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
  });

  it('is not asked for by a cashier', async () => {
    openAs('/');
    await screen.findByRole('heading', { name: /منى عادل/ });
    expect(api.sent('GET /branches/b1/dashboard')).toHaveLength(0);
  });
});
