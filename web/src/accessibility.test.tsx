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
  id: 'n1', type: 'LOW_STOCK', severity: 'Warning', branchId: 'b1', titleKey: 'notifications:lowStock.title', bodyKey: 'notifications:lowStock.body', parameters: { medicineName: 'Panadol', sellableQty: 3, reorderMin: 10 },
  entity: { type: 'Medicine', id: 'm1' }, status: 'Unread', createdAt: '2026-12-24T10:00:00Z',
};
const PERMISSIONS = [
  'catalog.medicines.read', 'catalog.medicines.create', 'identity.users.read', 'identity.users.create', 'identity.roles.read', 'org.branches.read', 'org.organization.read', 'settings.branch.manage',
  'settings.organization.manage', 'notifications.read', 'audit.logs.read', 'procurement.suppliers.read', 'procurement.suppliers.manage', 'patients.profiles.read', 'patients.profiles.manage',
  'prescriptions.prescriptions.read', 'prescriptions.prescriptions.create', 'sales.cash-sessions.open-close', 'sales.cash-sessions.manage',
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
  api.on('GET /notifications', all([notification]));
  api.on('GET /notifications/unread-count', () => ({ body: { total: 1, byBranch: { b1: 1 } } }));
  api.on('GET /audit/event-types', () => ({ body: [{ code: 'IDENTITY.USER_UPDATED', category: 'Security' }] }));
  for (const list of ['GET /audit/logs', 'GET /catalog/medicines', 'GET /suppliers', 'GET /patients', 'GET /branches/b1/prescriptions', 'GET /prescribers', 'GET /branches/b1/cash-sessions']) api.on(list, all([]));
}

// Selling, receiving and dispensing are added here with their screens.
const PAGES = [
  '/', '/settings/account', '/notifications', '/audit', '/catalog/medicines', '/catalog/medicines/new', '/suppliers', '/suppliers/new', '/patients', '/patients/new',
  '/b/b1/prescriptions', '/b/b1/prescriptions/new', '/b/b1/cash-sessions', '/settings/users', '/settings/users/new', '/settings/roles',
];

describe.each(['ar', 'en'] as const)('accessibility in %s (US-10-23, FR-10-051, NFR-G-08)', (language) => {
  it.each(PAGES)('%s has no violation', async (path) => {
    stubData();
    openAs(path, { permissions: PERMISSIONS } satisfies Partial<Me>, language);
    await screen.findByRole('heading', { level: 1 });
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
