import { screen, waitFor } from '@testing-library/react';
import axe from 'axe-core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Me } from './auth/session';
import { api, openAs, renderApp, stubApi } from './test/app';

stubApi();
beforeEach(() => void vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null)); // jsdom has none and complains

const all = (items: unknown[]) => () => ({ body: { items, page: 1, pageSize: 25, totalCount: items.length, nextCursor: null } });
const role = { id: 'r1', systemCode: 'CASHIER', nameEn: 'Cashier', nameAr: 'الكاشير', isSystem: true };
const user = { id: 'u2', fullName: 'علي حسن', email: 'ali@example.eg', phoneNumber: null, status: 'Active', lockedUntil: null, allBranches: false, roles: [role], branches: [{ branchId: 'b1', isDefault: true }], createdAt: '2026-12-01T08:00:00Z' };
const notification = {
  id: 'n1', type: 'LOW_STOCK', severity: 'Warning', branchId: 'b1', titleKey: 'notifications:lowStock.title', bodyKey: 'notifications:lowStock.body', parameters: { medicineName: { en: 'Panadol', ar: 'بنادول' }, sellableQty: 3, reorderMin: 10 },
  entity: { type: 'Medicine', id: 'm1' }, status: 'Unread', createdAt: '2026-12-24T10:00:00Z',
};
const PERMISSIONS = ['catalog.medicines.import', 'procurement.purchase-orders.read', 'procurement.purchase-orders.create', 'catalog.costs.read',
  'catalog.medicines.read', 'catalog.medicines.create', 'identity.users.read', 'identity.users.create', 'identity.roles.read', 'identity.roles.manage', 'org.branches.read', 'org.organization.read', 'settings.branch.manage',
  'settings.organization.manage', 'notifications.read', 'audit.logs.read', 'audit.chain.verify', 'audit.reports.read', 'procurement.suppliers.read', 'procurement.suppliers.manage', 'patients.profiles.read', 'patients.profiles.manage', 'patients.profiles.merge',
  'prescriptions.prescriptions.read', 'prescriptions.prescriptions.create', 'sales.cash-sessions.open-close', 'sales.cash-sessions.manage',
  'inventory.stock.read', 'inventory.batches.read', 'inventory.batches.update-metadata', 'inventory.movements.read', 'inventory.reorder-settings.manage', 'inventory.reconciliation.read', 'inventory.batches.quarantine', 'inventory.stocktakes.manage', 'inventory.stocktakes.approve', 'reports.inventory.read', 'reports.export',
  'procurement.supplier-ledger.read', 'procurement.supplier-ledger.manage', 'procurement.supplier-payments.create', 'procurement.supplier-payments.reverse',
  'finance.expenses.manage', 'finance.cash.manage', 'reports.finance.read', 'reports.sales.read', 'reports.projections.manage',
];

/** WCAG 2.2 A and AA. Contrast needs a real layout, which jsdom does not have; contrast.test.ts calculates it. */
async function violations(): Promise<string[]> {
  const result = await axe.run(document, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'], rules: { 'color-contrast': { enabled: false } } });
  expect(result.passes.length).toBeGreaterThan(10);
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.html).join(' ')}`);
}

function stubData() {
  api.on('GET /users', all([user]));
  api.on('GET /roles', () => ({ body: [role] }));
  api.on('GET /roles/r1', () => ({ body: { ...role, permissions: ['sales.pos.sell'], description: null, userCount: 1, maxDiscountPercent: null }, etag: '"1"' }));
  api.on('GET /permissions', () => ({ body: [{ module: 'sales', permissions: [{ code: 'sales.pos.sell', nameEn: 'Sell', nameAr: 'البيع', descriptionEn: 'Complete sales', descriptionAr: 'إتمام البيع' }] }] }));
  api.on('GET /audit/chain', () => ({ body: { lastSequence: 5, lastHash: 'a'.repeat(64), lastSealedAt: '2026-12-24T10:00:00Z', unsealed: 0 } }));
  api.on('GET /audit/chain/verifications', all([{ id: 'v1', trigger: 'Scheduled', full: true, requestedBy: null, result: 'Failed', entriesChecked: 5, firstFailingSequence: 6, failureReason: 'SequenceGap', startedAt: '2026-12-24T10:00:00Z' }]));
  api.on('GET /audit/reports/suspicious-activity', () => ({ body: { evaluatedUntil: '2026-12-23', items: [{ id: 'f1', businessDate: '2026-12-23', rule: 'ExcessiveVoids', branchId: 'b1', userId: 'u2', userName: 'علي حسن', count: 4, threshold: 3, auditLogIds: ['a1'], times: ['2026-12-23T10:00:00Z'] }] } }));
  api.on('GET /auth/mfa', () => ({ body: { available: true, enabled: true, enabledAt: '2026-12-24T10:00:00Z', recoveryCodesLeft: 2, requiredByPolicy: false } }));
  api.on('GET /notifications', all([notification]));
  api.on('GET /notifications/unread-count', () => ({ body: { total: 1, byBranch: { b1: 1 } } }));
  api.on('GET /audit/event-types', () => ({ body: [{ code: 'IDENTITY.USER_UPDATED', category: 'Security' }] }));
  for (const list of ['GET /audit/logs', 'GET /audit/activity', 'GET /catalog/medicines', 'GET /suppliers', 'GET /patients', 'GET /branches/b1/prescriptions', 'GET /prescribers', 'GET /branches/b1/cash-sessions']) api.on(list, all([]));
  const m = { id: 'm1', code: 'M1', tradeNameEn: 'Panadol', tradeNameAr: 'بنادول', strengthText: null, packSize: 20 };
  const movement = {
    id: 'v1', batchId: 'x1', batchNumber: 'AB1', batchSequence: 1, type: 'Receipt', quantityDelta: 40, balanceAfter: 40, sourceDocumentType: 'GoodsReceipt', sourceDocumentId: 'd1', sourceDocumentNumber: 'CAI01-RCV-2026-000001',
    occurredAt: '2026-12-24T10:00:00Z', businessDate: '2026-12-24', userId: 'u2', unitCost: 2,
  };
  const batch = {
    id: 'x1', medicine: m, batchNumber: 'AB1', expiryDate: '2027-08-31', supplierId: null, sellingPriceOverride: null, status: 'Active', onHand: 40, reserved: 0, sellable: 0, ineligibleReason: 'DoNotSellWindow', quarantinedAt: null, quarantinedBy: null, recallReference: null, quarantineReason: null,
    createdAt: '2026-12-24T10:00:00Z', unitCost: 2, onHandValue: 80, movements: [movement],
  };
  const stock = '/branches/b1/inventory';
  api.on('GET /catalog/categories/tree', () => ({ body: [] }));
  api.on('GET /catalog/medicines/m1', () => ({ body: m }));
  api.on(`GET ${stock}/stock`, all([{ medicine: m, onHand: 40, reserved: 0, sellable: 0, nearExpiry: 0, expired: 0, quarantined: 0, earliestSellableExpiry: null, reorderMin: 50, isLow: true, onHandValue: 80 }]));
  api.on(`GET ${stock}/medicines/m1/stock-card`, all([movement]));
  api.on(`GET ${stock}/batches`, all([batch]));
  api.on(`GET ${stock}/batches/x1`, () => ({ body: batch, etag: '"1"' }));
  api.on(`GET ${stock}/low-stock`, all([{ medicine: m, sellable: 0, minQuantity: 50, maxQuantity: 90, suggestedQuantity: 90, suggestedPacks: 5, lowStockSince: null }]));
  api.on(`GET ${stock}/reorder-settings`, all([{ medicine: m, minQuantity: 50, maxQuantity: 90, isActive: true, updatedAt: '2026-12-24T10:00:00Z', updatedBy: 'u2', etag: '"1"' }]));
  const supplier = { id: 's1', code: 'SUP-1', nameEn: 'Ibnsina', nameAr: 'ابن سينا', status: 'Active', paymentTermsDays: 30, contacts: [] };
  const payment = {
    id: 'p1', number: 'CAI01-SPY-2026-000001', status: 'Recorded', supplier, paymentDate: '2026-12-24', method: 'Cash', amount: 600, allocatedAmount: 100, unallocatedAmount: 500, recordedAt: '2026-12-24T10:00:00Z', recordedByName: 'Mona',
    allocations: [{ id: 'a1', supplierInvoiceId: 'i1', invoiceNumber: 'CAI01-SINV-2026-000001', supplierInvoiceNumber: 'A-1', dueDate: '2026-12-01', amount: 100 }],
  };
  const aging = { supplier, openingBalance: 0, notDue: 5, days1To30: 0, days31To60: 0, days61To90: 0, over90: 0, unappliedCredits: 0, balance: 5, overdue: 0 };
  const figures = { from: '2026-01-01', to: '2026-12-24', items: [{ supplier, receiptCount: 2, datedOrders: 2, onTimeOrders: 1, onTimePercent: 50, orderedPacks: 20, receivedPacks: 18, fillRatePercent: 90, priceVariancePercent: null, returnRatePercent: 5 }] };
  api.on('GET /branches/b1/supplier-performance', () => ({ body: figures }));
  api.on('GET /suppliers/s1/performance', () => ({ body: figures }));
  api.on('GET /medicines/m1/supplier-prices', () => ({ body: { ...figures, items: [{ supplier, price: { lastPackPrice: 120, lowestPackPrice: 100, highestPackPrice: 120, averagePackPrice: 113.33, unitCost: 11.3333, bonusRatio: 0, paidPacks: 30, bonusPacks: 0, receiptCount: 2 } }] } }));
  api.on('GET /branches/b1/purchase-suggestions', () => ({ body: { items: [{ medicine: m, sellable: 30, onOrder: 20, minQuantity: 60, maxQuantity: 120, suggestedPacks: 7, waitingPacks: 2, supplier, lowSince: '2026-12-24T10:00:00Z' }] } }));
  api.on('GET /suppliers/s1', () => ({ body: supplier, etag: '"1"' }));
  api.on('GET /suppliers/s1/ledger', () => ({ body: { openingBalance: 0, totalDebit: 0, totalCredit: 5, closingBalance: 5, hasEntries: true, nextCursor: null, items: [{ id: 'e1', businessDate: '2026-12-24', type: 'Invoice', branchId: 'b1', branchName: 'Main', documentId: 'i1', number: 'A-1', debit: 0, credit: 5, balance: 5 }] } }));
  api.on('GET /branches/b1/sales/s1/dispensing-labels', () => ({
    body: {
      saleId: 's1', invoiceNumber: 'CAI01-INV-2026-000001', language: 'both', widthMm: 50, heightMm: 30, dispensedOn: '2026-12-24', branchNameAr: 'الفرع الرئيسي', branchNameEn: null, branchPhone: null,
      labels: [{ itemId: 'i1', medicineId: 'm1', medicineNameEn: 'Amoxil', medicineNameAr: null, strengthText: '500 mg', insteadOf: { nameEn: 'Augmentin', nameAr: null, strengthText: null }, dosage: '1', frequency: null, route: 'Oral', instructions: 'x '.repeat(200), quantityBaseUnits: 10, baseUnitNameEn: 'capsule', baseUnitNameAr: null, prescriptionNumber: 'CAI01-RX-2026-000001', patientName: 'منى عادل' }],
    },
  }));
  api.on('GET /branches/b1/supplier-payments', all([payment]));
  api.on('GET /branches/b1/supplier-payments/p1', () => ({ body: payment }));
  api.on('GET /branches/b1/suppliers/s1/open-invoices', () => ({ body: { items: [{ id: 'i1', number: 'CAI01-SINV-2026-000001', supplierInvoiceNumber: 'A-1', dueDate: '2026-12-01', isOverdue: true, outstandingAmount: 5, proposedAmount: 0 }], totalOutstanding: 5, balance: 5, unallocatedPayments: 0 } }));
  api.on('GET /branches/b1/supplier-aging', () => ({ body: { items: [aging], totals: { ...aging, supplier: null }, page: 1, pageSize: 25, totalCount: 1, meta: { report: 'supplier-aging', businessDate: '2026-12-24', asOf: '2026-12-24', currency: 'EGP', dataAsOf: '2026-12-24T10:00:00Z' } } }));
  const category = { id: 'ec1', nameAr: 'كهرباء', nameEn: 'Electricity', isActive: true, eTag: '"1"' };
  const expense = { id: 'e1', category, amount: 5, expenseDate: '2026-12-24', paymentMethod: 'Cash', paymentSource: 'CashDrawer', cashSessionId: 's1', description: 'Bill', referenceNumber: null, status: 'Approved', recordedAt: '2026-12-24T10:00:00Z', recordedByName: 'Mona', attachments: [{ id: 'f1', contentType: 'image/png', sizeBytes: 9, createdAt: '2026-12-24T10:00:00Z' }] };
  const meta = { report: 'x', businessDate: '2026-12-24', from: '2026-12-01', to: '2026-12-24', currency: 'EGP', dataAsOf: '2026-12-24T10:00:00Z' };
  const report = (name: string, items: object[], totals: object) => api.on(`GET /branches/b1/reports/${name}`, () => ({ body: { items, totals, page: 1, pageSize: 25, totalCount: items.length, meta } }));
  api.on('GET /expense-categories', () => ({ body: { items: [category] } }));
  api.on('GET /branches/b1/expenses', all([expense]));
  api.on('GET /branches/b1/expenses/e1', () => ({ body: expense }));
  report('expenses', [{ entry: { ...expense, expenseId: 'e1', kind: 'Expense', businessDate: '2026-12-24', byName: 'Mona' }, category, count: 1, amount: 5 }], { count: 1, amount: 5, categories: [] });
  const medicine = { id: 'm1', code: 'M1', nameEn: 'Panadol', nameAr: 'بنادول' };
  report('sales/analysis', [{ medicine, quantitySold: 1, quantityPacks: 1, saleCount: 1, grossSales: 1, discounts: 0, salesReturns: 0, netSales: 1, share: 100 }], { quantitySold: 1, saleCount: 1, grossSales: 1, discounts: 0, salesReturns: 0, netSales: 1, share: 100 });
  report('sales/returns', [], { returnRatePct: null });
  report('tax-summary', [], { netTaxCollected: 0, inputTax: [], inputTaxTotal: 0 });
  report('inventory/losses', [], { quantity: 0, costValue: 0, types: [] });
  report('operating-summary', [{ line: 'netSales', amount: 5 }], {});
  api.on('GET /branches/b1/dashboard', () => ({ body: { businessDate: '2026-12-24', currency: 'EGP', dataAsOf: '2026-12-24T10:00:00Z', sales: { netSales: 1, saleCount: 1, averageBasket: 1, trend: [{ businessDate: '2026-12-24', netSales: 1 }] }, expiry: { expired: 1, nearExpiry: 1 } } }));
  api.on('GET /branches/b1/reports/projections', () => ({ body: { updatedUntil: '2026-12-24T10:00:00Z', lastNightCheck: '2026-12-24', rebuild: null, differences: [{ businessDate: '2026-12-23', metric: 'netSales', stored: 1, calculated: 2, foundAt: '2026-12-24T00:00:00Z' }] } }));
  const stocktake = {
    id: 't1', type: 'Cycle', number: 'CAI01-STK-2026-000001', status: 'PendingApproval', note: null, round: 1, recountReason: null, lineCount: 2, openCount: 0, excludedCount: 1, createdAt: '2026-12-24T10:00:00Z', createdBy: 'u2',
    startedAt: '2026-12-24T10:00:00Z', startedBy: 'u2', submittedAt: '2026-12-24T12:00:00Z', submittedBy: 'u2', needsAnotherPerson: false, medicines: [m], categoryIds: [], totals: { lines: 1, surplus: 0, shortage: -6, withoutCost: 1 },
  };
  const line = { id: 'l1', medicine: m, batchNumber: 'AB1', expiryDate: '2027-08-31', isFound: false, sharesLabel: true, isOpen: false, isReturned: false, countedQuantity: 37, countedAt: '2026-12-24T11:00:00Z', countedBy: 'u2', excludeReason: null, excludeNote: null, batchId: 'x1', expected: 40, variance: -3, varianceValue: -6, unitCost: 2 };
  api.on(`GET ${stock}/stocktakes`, all([stocktake]));
  api.on(`GET ${stock}/stocktakes/t1`, () => ({ body: stocktake, etag: '"1"' }));
  api.on(`GET ${stock}/stocktakes/t1/lines`, all([line, { ...line, id: 'l2', isFound: true, batchId: undefined, countedQuantity: null, excludeReason: 'Other', excludeNote: 'Shelf is closed' }]));
  api.on(`GET ${stock}/stocktakes/t2`, () => ({ body: { ...stocktake, id: 't2', status: 'Counting', round: 2, recountReason: 'Count the shelf again' }, etag: '"1"' }));
  api.on(`GET ${stock}/stocktakes/t2/lines`, all([{ ...line, isOpen: true, isReturned: true }]));
  const person = { id: 'p1', patientCode: 'PAT-000001', fullName: 'هالة محمود', maskedPhone: '•••••••5678', ageYears: 46, status: 'Active' };
  api.on('GET /patients/duplicate-candidates', all([{ first: person, second: { ...person, id: 'p2' }, matchReasons: ['SamePhone'] }]));
  for (const id of ['p1', 'p2']) {
    api.on(`GET /patients/${id}`, () => ({ body: { ...person, id, mobilePhone: `+2010${id}`, email: null, addressLine: null, dateOfBirth: null, birthYear: 1980, gender: null, deactivatedAt: null, deactivationReason: null }, etag: '1' }));
    api.on(`GET /patients/${id}/consents`, () => ({ body: { effective: { MedicalDataStorage: null, Notifications: 'Granted' }, items: [] } }));
  }
  api.on('GET /exports', () => ({ body: { items: [{ id: 'e1', kind: 'report', branchId: 'b1', status: 'Completed', fileName: 'profit.csv', rowCount: 9, sizeBytes: 9, failureCode: null, requestedAt: '2026-12-24T10:00:00Z', completedAt: '2026-12-24T10:00:00Z', expiresAt: '2026-12-25T10:00:00Z' }] } }));
  api.on('GET /inventory/reconciliation-runs', all([{ id: 'r1', businessDate: '2026-12-24', runAt: '2026-12-24T10:00:00Z', requestedBy: null, batchesChecked: 1, openFindings: 1, newFindings: 1 }]));
  api.on('GET /inventory/reconciliation-runs/r1/findings', all([{ id: 'f1', branchId: 'b1', batchId: 'x1', batchNumber: 'AB1', checkCode: 'ON_HAND_SUM', expectedValue: '40', actualValue: '41', firstDetectedAt: '2026-12-24T10:00:00Z', resolvedAt: null }]));
}

// Selling, receiving and dispensing are added here with their screens.
const PAGES = [
  '/', '/settings/account', '/notifications', '/audit', '/audit/activity', '/audit/chain', '/audit/suspicious', '/catalog/medicines', '/catalog/medicines/new', '/catalog/medicines/import', '/b/b1/catalog/shelf-labels', '/b/b1/procurement/suggestions', '/b/b1/procurement/supplier-performance', '/b/b1/procurement/supplier-prices?medicineId=m1', '/suppliers', '/suppliers/new', '/patients', '/patients/new', '/patients/duplicates', '/patients/p1/merge?with=p2',
  '/b/b1/sales/s1/labels', '/b/b1/prescriptions', '/b/b1/prescriptions/new', '/b/b1/cash-sessions', '/settings/users', '/settings/users/new', '/settings/roles', '/settings/roles/new', '/two-step',
  '/b/b1/stock', '/b/b1/stock/medicines/m1', '/b/b1/stock/batches', '/b/b1/stock/batches/x1', '/b/b1/stock/low-stock', '/b/b1/stock/reorder-settings', '/stock/reconciliation', '/stock/reconciliation/r1',
  '/b/b1/inventory/stocktakes', '/b/b1/inventory/stocktakes/new', '/b/b1/inventory/stocktakes/t1', '/b/b1/inventory/stocktakes/t2',
  '/suppliers/s1', '/b/b1/procurement/supplier-payments', '/b/b1/procurement/supplier-payments/new?supplierId=s1', '/b/b1/procurement/supplier-payments/p1', '/b/b1/reports/supplier-aging', '/exports', '/b/b1/expenses', '/b/b1/expenses/new', '/b/b1/expenses/e1', '/expense-categories', '/b/b1/reports/expenses', '/b/b1/reports/figures', '/b/b1/reports/analysis', '/b/b1/reports/returns', '/b/b1/reports/tax', '/b/b1/reports/abc', '/b/b1/reports/sales-trend', '/b/b1/reports/slow-moving', '/b/b1/reports/expiry-forecast', '/b/b1/reports/losses', '/b/b1/reports/operating-summary',
];

describe.each(['ar', 'en'] as const)('accessibility in %s (US-10-23, FR-10-051, NFR-G-08)', (language) => {
  it.each(PAGES)('%s has no violation', async (path) => {
    stubData();
    openAs(path, { permissions: PERMISSIONS } satisfies Partial<Me>, language);
    await screen.findByRole('heading', { level: 1 });
    if ((path.includes('/stock') && !path.endsWith('/stocktakes/new')) || path.includes('supplier-') || path === '/suppliers/s1') await screen.findByRole('table');
    await waitFor(() => expect(document.documentElement).toHaveAttribute('lang', language));

    expect(await violations()).toEqual([]);
  });
});

it.each(['/login', '/forgot-password', '/accept-invitation?token=abc'])('%s has no violation', async (path) => {
  window.history.replaceState(null, '', path);
  renderApp();
  await screen.findByRole('heading', { level: 1 });

  expect(await violations()).toEqual([]);
});
