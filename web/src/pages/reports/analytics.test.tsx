import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';

stubApi();

const API = 'GET /branches/b1/reports/analytics';
const meta = { report: 'x', businessDate: '2026-11-10', currency: 'EGP', dataAsOf: '2026-11-10T08:00:00Z' };
const period = { from: '2026-11-01', to: '2026-11-10' };
const answer = (items: object[], totals: object, dates: object = {}) => ({ body: { meta: { ...meta, ...dates }, items, totals, page: 1, pageSize: 25, totalCount: items.length } });
const reader = { permissions: ['reports.finance.read', 'reports.inventory.read', 'reports.export'] };
const medicine = { id: 'm1', code: 'A1', nameEn: 'Medicine A', nameAr: 'دواء أ' };
const cells = (row: HTMLElement) => [...(row as HTMLTableRowElement).cells].map((c) => c.textContent.replace(/[\u200e\u200f\u061c]/g, '').trim());
const rows = async (name: string) => within(await screen.findByRole('table', { name })).getAllByRole('row');

// US-09-22-AC1, FR-09-049
it('the ABC analysis shows rank, class and shares, and what each class is together', async () => {
  const classes = [{ class: 'A', medicineCount: 1, netSales: 125, share: 78.13 }, { class: 'B', medicineCount: 0, netSales: 0, share: 0 }, { class: 'C', medicineCount: 0, netSales: 0, share: 0 }];
  api.on(`${API}/abc`, () => answer([{ rank: 1, medicine, quantitySold: 10, quantityPacks: 10, netSales: 125, share: 78.13, cumulativeShare: 78.13, class: 'A' }], { netSales: 160, share: 100, classes }, period));
  openAs('/b/b1/reports/abc', reader);
  const table = await rows('ABC analysis');
  expect(cells(table[1])).toEqual(['1', expect.stringContaining('Medicine A'), 'A', '125.00', '78.13%', '78.13%', '', '10']);
  expect(cells(table[2])[3]).toBe('160.00');
  expect(screen.getByText('Class A: up to 80%').nextElementSibling).toHaveTextContent('Medicines: 1125.00 (78.13%)');
});

// US-09-22-AC1, AC2, FR-09-050
it('the trend is asked for by week and compared with the year before', async () => {
  api.on(`${API}/sales-trend`, ({ url }) => answer([url.searchParams.get('granularity') === 'week' ? { from: '2026-11-07', to: '2026-11-10', netSales: 40, previousNetSales: 20, changePct: 100 } : { from: '2026-11-07', to: '2026-11-07', netSales: 10, previousNetSales: 0, changePct: null }], { netSales: 40, previousNetSales: 20, changePct: 100 }, period));
  openAs('/b/b1/reports/sales-trend', reader);
  expect(cells((await rows('Sales over time'))[1]).slice(0, 4)).toEqual(['07/11/2026', '10.00', '0.00', '—']);
  await userEvent.selectOptions(screen.getByLabelText('One row for each'), 'Week');
  await waitFor(async () => expect(cells((await rows('Sales over time'))[1]).slice(1, 4)).toEqual(['40.00', '20.00', '100%']));
});

// US-09-22-AC1, FR-09-050
it('slow-moving stock says when it was last sold, in Arabic too', async () => {
  const idle = { medicine, category: { id: 'c1', nameEn: 'Pain', nameAr: 'مسكنات' }, onHand: 40, onHandPacks: 4, costValue: 100, lastSaleDate: null, daysSinceSale: null };
  api.on(`${API}/slow-moving`, () => answer([idle], { onHand: 40, onHandPacks: null, costValue: 100, lastSaleDate: null, daysSinceSale: null }));
  openAs('/b/b1/reports/slow-moving', reader, 'ar');
  expect(cells((await rows('أصناف راكدة'))[1])).toEqual([expect.stringContaining('Medicine A'), 'مسكنات', '40', '4', '100.00', 'لم يُبع قط', '—']);
  await userEvent.selectOptions(screen.getByLabelText('لم تُبع خلال'), '180');
  await waitFor(() => expect(api.sent(`${API}/slow-moving`).at(-1)!.url.searchParams.get('slowMovingDays')).toBe('180'));
});

// US-09-22-AC1, FR-09-050
it('the forecast is called an estimate', async () => {
  const batch = { id: 'x1', batchNumber: 'AB1', expiryDate: '2027-01-30', class: 'Sellable', unitCost: 2 };
  api.on(`${API}/expiry-forecast`, () => answer([{ medicine, batch, daysToExpiry: 29, onHand: 110, averageDailySales: 1, unsoldUnits: 81, expectedLoss: 162 }], { daysToExpiry: null, onHand: 110, averageDailySales: null, unsoldUnits: 81, expectedLoss: 162 }));
  openAs('/b/b1/reports/expiry-forecast', reader);
  expect(await screen.findByText(/This is an estimate/)).toBeInTheDocument();
  expect(cells((await rows('Expected expiry loss'))[1]).slice(1)).toEqual(['AB1', '30/01/2027', '29', '110', '1', '81', '162.00']);
});
