import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { CashReport } from '../cash/cash';
import type { CashDifference, DailySales, ExpiringStock, MedicineRef, Profit, StockValue } from './reports';

stubApi();

const API = '/branches/b1/reports';
const PAGE = '/b/b1/reports';
const manager = { permissions: ['reports.sales.read', 'reports.finance.read', 'reports.inventory.read', 'reports.export', 'catalog.medicines.read'] };
const meta = { report: 'sales-daily', businessDate: '2026-11-10', from: '2026-11-08', to: '2026-11-09', currency: 'EGP', dataAsOf: '2026-11-10T08:00:00Z' };
const present = { ...meta, from: undefined, to: undefined };
const page = (items: object[], totals: object, about: object = meta) => ({ body: { meta: about, items, totals, page: 1, pageSize: 25, totalCount: items.length } });
const lastQuery = (report: string) => Object.fromEntries(api.sent(`GET ${API}/${report}`).at(-1)!.url.searchParams);
/** The texts of a row, without the invisible marks around numbers. */
const cells = (row: HTMLElement) => [...(row as HTMLTableRowElement).cells].map((c) => c.textContent.replace(/[\u200e\u200f\u061c]/g, '').trim());

const a: MedicineRef = { id: 'm1', code: 'A1', nameEn: 'Medicine A', nameAr: 'دواء أ' };
const b: MedicineRef = { id: 'm2', code: 'B1', nameEn: 'Medicine B', nameAr: null };

// The worked example of SPEC-09 §6.3.
const day: DailySales = {
  businessDate: '2026-11-09', saleCount: 2, grossSales: 600, discounts: 20, salesReturns: 100, netSales: 480, netTaxCollected: 14,
  payments: [{ method: 'Cash', received: 480, refunded: 100 }, { method: 'Card', received: 114, refunded: 0 }], averageBasket: 290, voidCount: 1, voidedAmount: 50,
};
const quiet: DailySales = { ...day, businessDate: '2026-11-08', saleCount: 0, grossSales: 0, discounts: 0, salesReturns: 0, netSales: 0, netTaxCollected: 0, payments: [], averageBasket: null, voidCount: 0, voidedAmount: 0 };

describe('daily sales', () => {
  beforeEach(() => api.on(`GET ${API}/sales/daily`, () => page([quiet, day], { ...day, businessDate: undefined })));

  // US-09-03-AC1, AC2
  it('shows every day with the totals the server sent', async () => {
    openAs(`${PAGE}/sales`, manager);
    const table = await screen.findByRole('table', { name: 'Daily sales' });
    const rows = within(table).getAllByRole('row');
    expect(cells(rows[1])).toEqual(['08/11/2026', '0', '0.00', '0.00', '0.00', '0.00', '0.00', '0.00', '0.00', '0.00', '0.00', '—', '0', '0.00']);
    expect(cells(rows[2])).toEqual(['09/11/2026', '2', '600.00', '20.00', '100.00', '480.00', '14.00', '480.00', '100.00', '114.00', '0.00', '290.00', '1', '50.00']);
    expect(cells(rows[3])).toEqual(['Total', '2', '600.00', '20.00', '100.00', '480.00', '14.00', '480.00', '100.00', '114.00', '0.00', '290.00', '1', '50.00']);
    expect(screen.getByText('From 08/11/2026 to 09/11/2026')).toBeInTheDocument();
    expect(screen.getByText(/^Amounts in EGP\. Figures as of 10\/11\/2026 10:00/)).toBeInTheDocument();
  });

  it('is in Arabic, from right to left', async () => {
    openAs(`${PAGE}/sales`, manager, 'ar');
    const table = await screen.findByRole('table', { name: 'المبيعات اليومية' });
    expect(document.documentElement).toHaveAttribute('dir', 'rtl');
    expect(within(table).getByRole('columnheader', { name: 'صافي المبيعات' })).toBeInTheDocument();
    expect(cells(within(table).getAllByRole('row')[2])[5]).toBe('480.00');
    expect(screen.getByRole('option', { name: 'هذا الشهر' })).toBeInTheDocument();
  });

  // US-09-01-AC2
  it('asks for a ready period, or for own dates that start with the ones shown', async () => {
    openAs(`${PAGE}/sales`, manager);
    await screen.findByRole('table');
    expect(lastQuery('sales/daily')).toEqual({ preset: 'ThisMonth' });
    await userEvent.selectOptions(screen.getByLabelText('Period'), 'LastWeek');
    await waitFor(() => expect(lastQuery('sales/daily')).toEqual({ preset: 'LastWeek' }));
    await userEvent.selectOptions(screen.getByLabelText('Period'), 'Other dates');
    await waitFor(() => expect(lastQuery('sales/daily')).toEqual({ from: '2026-11-08', to: '2026-11-09' }));
    expect(screen.getByLabelText('From')).toHaveValue('2026-11-08');
  });

  it('is sorted by the server with a click on a column', async () => {
    openAs(`${PAGE}/sales`, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Net sales' }));
    await waitFor(() => expect(lastQuery('sales/daily')).toMatchObject({ sort: '-netSales' }));
    expect(await screen.findByRole('columnheader', { name: 'Net sales' })).toHaveAttribute('aria-sort', 'descending');
    await userEvent.click(screen.getByRole('button', { name: 'Net sales' }));
    await waitFor(() => expect(lastQuery('sales/daily')).toMatchObject({ sort: 'netSales' }));
  });

  // US-09-01-AC4
  it('explains a period that is too long', async () => {
    api.on(`GET ${API}/sales/daily`, () => ({ status: 422, body: { code: 'REPORTS.RANGE_REQUIRES_EXPORT' } }));
    openAs(`${PAGE}/sales?preset=Custom&from=2024-01-01&to=2026-11-09`, manager);
    expect(await screen.findByRole('alert')).toHaveTextContent('choose a shorter period');
  });

  // US-09-19-AC1: the button is the way out of a period that is too long
  it('has the file of a long period made in the background', async () => {
    api.on(`GET ${API}/sales/daily`, () => ({ status: 422, body: { code: 'REPORTS.RANGE_REQUIRES_EXPORT' } }));
    api.on('POST /report-exports', () => ({ status: 202, body: { id: 'e1', status: 'Queued' } }));
    openAs(`${PAGE}/sales?preset=Custom&from=2024-01-01&to=2026-11-09`, manager);
    await userEvent.click(await screen.findByRole('button', { name: 'Make the file in the background' }));
    expect(await screen.findByText(/The file is being made/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open my files' })).toHaveAttribute('href', '/exports');
    expect(api.sent('POST /report-exports')[0].body).toEqual({ reportType: 'sales/daily', branchId: 'b1', format: 'csv', parameters: { from: '2024-01-01', to: '2026-11-09', lang: 'en' } });
  });
});

describe('file of a report', () => {
  beforeEach(() => api.on(`GET ${API}/sales/daily`, () => page([day], day)));

  // US-09-18-AC1
  it('has the same choices as the page and the language of the interface', async () => {
    URL.createObjectURL = vi.fn(() => 'blob:file');
    URL.revokeObjectURL = vi.fn();
    let name = '';
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      name = this.download;
    });
    openAs(`${PAGE}/sales?preset=LastWeek&sort=-netSales&page=1`, manager, 'ar');
    await screen.findByRole('table');
    await userEvent.click(screen.getByRole('button', { name: 'تنزيل ملف CSV' }));
    await waitFor(() => expect(name).toBe('sales-daily-2026-11-08-2026-11-09.csv'));
    expect(lastQuery('sales/daily')).toEqual({ preset: 'LastWeek', sort: '-netSales', format: 'csv', lang: 'ar' });
    click.mockRestore();
  });

  // US-09-18-AC3
  it('is offered only with the permission to export', async () => {
    openAs(`${PAGE}/sales`, { permissions: ['reports.sales.read'] });
    await screen.findByRole('table');
    expect(screen.queryByRole('button', { name: 'Download CSV file' })).not.toBeInTheDocument();
  });
});

describe('gross profit', () => {
  const total: Profit = { netSales: 480, cogsSold: 410, cogsRestocked: 70, cogs: 340, grossProfit: 140, grossMarginPct: 29.17, negativeMargin: false };
  const rows: Profit[] = [
    { ...total, medicine: a, netSales: 380, cogsSold: 350, cogs: 280, grossProfit: 100, grossMarginPct: 26.32 },
    { ...total, medicine: b, netSales: 0, cogsSold: 35, cogsRestocked: 0, cogs: 35, grossProfit: -35, grossMarginPct: null, negativeMargin: true },
  ];

  // US-09-05-AC2, AC3, AC4
  it('is shown for each medicine, with losses in words', async () => {
    api.on(`GET ${API}/profit`, ({ url }) => page(url.searchParams.get('groupBy') === 'medicine' ? rows : [{ ...total, businessDate: '2026-11-09' }], total));
    openAs(`${PAGE}/profit?sort=businessDate`, manager);
    const byDay = await screen.findByRole('table', { name: 'Gross profit' });
    expect(cells(within(byDay).getAllByRole('row')[1])).toEqual(['09/11/2026', '480.00', '410.00', '70.00', '340.00', '140.00', '29.17%']);

    await userEvent.selectOptions(screen.getByLabelText('One row for each'), 'Medicine');
    await screen.findByRole('link', { name: 'Medicine A' });
    expect(lastQuery('profit')).toEqual({ preset: 'ThisMonth', groupBy: 'medicine' });
    const table = within(screen.getByRole('table')).getAllByRole('row');
    expect(cells(table[1]).slice(1)).toEqual(['380.00', '350.00', '70.00', '280.00', '100.00', '26.32%']);
    expect(cells(table[2]).slice(1)).toEqual(['0.00', '35.00', '0.00', '35.00', '-35.00 Loss', '—']);
    expect(cells(table[3])).toEqual(['Total', '480.00', '410.00', '70.00', '340.00', '140.00', '29.17%']);

    await userEvent.click(screen.getByLabelText('Only what lost money'));
    await waitFor(() => expect(lastQuery('profit')).toMatchObject({ negativeOnly: 'true' }));
  });
});

describe('cash differences', () => {
  const session = { id: 'c1', businessDate: '2026-11-09', cashierName: 'علي حسن', openedAt: '2026-11-09T08:00:00Z', closedAt: '2026-11-09T16:00:00Z', closedByName: 'علي حسن', varianceNote: 'Wrong change', refusedCounts: 3 };
  const difference: CashDifference = { session, expectedCash: 730, countedCash: 725, variance: -5, shortages: -5, overages: 0 };

  // US-09-07-AC5
  it('are listed with what is missing and lead to the report of the session', async () => {
    const z: CashReport = {
      type: 'Z', openingFloat: 500, cashSales: 530, cashVoids: 50, cashRefunds: 100, cashIn: 0, cashOut: 0, expensePayouts: 150, expensePayoutReversals: 0, expectedCash: 730,
      session: {
        id: 'c1', userId: 'u2', userName: 'علي حسن', status: 'Closed', openedAt: session.openedAt, openingBusinessDate: '2026-11-09', openingFloat: 500, refusedCounts: 3,
        closing: { type: 'Normal', closedAt: session.closedAt, closedByName: 'علي حسن', countedCash: 725, denominations: null, expectedCash: 730, variance: -5, varianceNote: null, forceCloseReason: null },
      },
      sales: { saleCount: 2, grossAmount: 600, discountAmount: 20, taxes: [], totalAmount: 594, voidCount: 1, voidAmount: 50, returnCount: 1, returnTotalAmount: 100, netSalesAmount: 480, payments: [{ method: 'Cash', received: 530, voided: 50, refunded: 100 }, { method: 'Card', received: 114, voided: 0, refunded: 0 }] },
    };
    api.on(`GET ${API}/cash-reconciliation`, () => page([difference], { ...difference, session: undefined }));
    api.on(`GET ${API}/cash-sessions/c1`, () => ({ body: z }));
    openAs(`${PAGE}/cash-sessions`, manager);
    const row = await screen.findByRole('row', { name: /علي حسن/ });
    expect(row).toHaveTextContent('EGP 5.00 missing');
    expect(row).toHaveTextContent('Wrong change');
    const column = screen.getAllByRole('columnheader').findIndex((h) => h.textContent === 'Refused counts');
    expect(within(row).getAllByRole('cell')[column]).toHaveTextContent(/^3$/); // US-06-10-AC8
    await userEvent.click(screen.getByLabelText('Only sessions with a difference or a refused count'));
    await userEvent.click(screen.getByRole('button', { name: 'Difference' }));
    await waitFor(() => expect(lastQuery('cash-reconciliation')).toEqual({ preset: 'ThisMonth', nonZeroOnly: 'true', sort: '-absVariance' }));

    await userEvent.click(await screen.findByRole('link', { name: '09/11/2026' }));
    // US-09-07-AC1: the figures of the sales are on the report too.
    const report = await screen.findByRole('article', { name: 'Cash closing report (Z)' });
    const figure = (label: string) => within(report).getByText(label).nextElementSibling;
    for (const [label, text] of [['Expected cash', 'EGP 730.00'], ['Counted cash', 'EGP 725.00'], ['Refunds to customers', 'EGP 100.00'], ['Expenses paid from the drawer', 'EGP 150.00'], ['Number of sales', '2'], ['Number of voided sales', '1'], ['Number of returns', '1'], ['Received by card', 'EGP 114.00']]) {
      expect(figure(label), label).toHaveTextContent(text);
    }
  });
});

describe('stock', () => {
  const batch = { id: 'b1', batchNumber: 'X1', expiryDate: '2026-11-05', class: 'Expired', unitCost: 12.3456 } as const;
  const classes = { sellable: 3500, doNotSellWindow: 60, expired: 125, quarantined: 165 };

  // US-09-08-AC1, AC3
  it('is valued for each batch or medicine and in each class', async () => {
    const rows: StockValue[] = [{ batch, medicine: a, onHand: 10, reserved: 0, value: 123.46 }];
    api.on(`GET ${API}/inventory/valuation`, ({ url }) => page(url.searchParams.has('groupBy') ? [{ medicine: a, onHand: 134, reserved: 30, value: 3850, classes }] : rows, { onHand: 134, reserved: 30, value: 3850, classes }, present));
    openAs(`${PAGE}/stock`, manager);
    const row = await screen.findByRole('row', { name: /X1/ });
    expect(cells(row).slice(1)).toEqual(['X1', '05/11/2026', 'Expired', '12.3456', '10', '0', '123.46']);
    expect(lastQuery('inventory/valuation')).toEqual({});
    expect(screen.queryByLabelText('Period')).not.toBeInTheDocument();
    expect(screen.getByText('Quarantined', { selector: 'dt' }).nextElementSibling).toHaveTextContent('165.00');

    await userEvent.selectOptions(screen.getByLabelText('One row for each'), 'Medicine');
    await screen.findByRole('columnheader', { name: 'Quarantined' });
    expect(cells(within(screen.getByRole('table')).getAllByRole('row')[2])).toEqual(['Total', '134', '30', '3,850.00', '3,500.00', '60.00', '125.00', '165.00']);
    await userEvent.selectOptions(screen.getByLabelText('State'), 'Expired');
    await waitFor(() => expect(lastQuery('inventory/valuation')).toEqual({ groupBy: 'medicine', class: 'Expired' }));
  });

  // US-09-10-AC1, AC2
  it('that expires is listed with the totals of both sections', async () => {
    const expired: ExpiringStock = { section: 'Expired', batch, medicine: a, daysToExpiry: -5, onHand: 10, costValue: 123.46, retailValue: 180 };
    api.on(`GET ${API}/inventory/near-expiry`, () => page([expired], { expired: { section: 'Expired', onHand: 10, costValue: 123.46, retailValue: 180 }, nearExpiry: { section: 'NearExpiry', onHand: 7, costValue: 70, retailValue: 90 } }, present));
    openAs(`${PAGE}/expiry`, { permissions: ['reports.inventory.read'] });
    const row = await screen.findByRole('row', { name: /X1/ });
    expect(cells(row).slice(3)).toEqual(['05/11/2026', '-5', 'Expired', '10', '123.46', '180.00']);
    expect(within(row).queryByRole('link')).not.toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'Expires soon' })).getByText('70.00')).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('Expires within'), '30 days');
    await waitFor(() => expect(lastQuery('inventory/near-expiry')).toEqual({ days: '30' }));
  });
});

// US-09-02-AC5
it('the owner sees what the nightly check corrected and has a period calculated again', async () => {
  const state = { updatedUntil: '2026-11-10T08:00:00Z', lastNightCheck: '2026-11-10', differences: [{ businessDate: '2026-11-09', metric: 'grossSales', stored: 590, calculated: 600, foundAt: '2026-11-10T00:10:00Z' }], rebuild: null as object | null };
  api.on(`GET ${API}/projections`, () => ({ body: state }));
  api.on(`POST ${API}/projections/rebuild`, () => {
    state.rebuild = { id: 'r1', from: '2026-11-01', to: '2026-11-09', status: 'Completed', changedDays: 2, requestedAt: '2026-11-10T08:00:00Z', requestedByName: 'Mona' };
    return { status: 202, body: state.rebuild };
  });
  openAs(`${PAGE}/figures`, { permissions: ['reports.projections.manage'] });
  expect(await screen.findByRole('row', { name: /grossSales/ })).toHaveTextContent('590.00');
  await userEvent.click(screen.getByRole('button', { name: 'Calculate again' }));
  expect(await screen.findByText('Days that changed: 2')).toBeInTheDocument();
  expect(api.sent(`POST ${API}/projections/rebuild`)[0].headers.get('Idempotency-Key')).toBeTruthy();
});

// US-09-03-AC5, US-09-05-AC6
it('the menu has only the reports the user may read', async () => {
  openAs('/', { permissions: ['reports.inventory.read'] });
  const menu = within(await screen.findByRole('navigation', { name: 'Main menu' }));
  expect(menu.getByRole('heading', { name: 'Reports' })).toBeInTheDocument();
  expect(menu.getByRole('link', { name: 'Stock value' })).toBeInTheDocument();
  expect(menu.queryByRole('link', { name: 'Daily sales' })).not.toBeInTheDocument();
  expect(menu.queryByRole('link', { name: 'Gross profit' })).not.toBeInTheDocument();
});
