import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import type { Notification } from './notifications';

stubApi();
afterEach(() => vi.useRealTimers());

const reader = { permissions: ['notifications.read', 'identity.users.read'] };
const lowStock: Notification = {
  id: 'n1', type: 'LOW_STOCK', branchId: 'b1', severity: 'Warning', titleKey: 'notifications:lowStock.title', bodyKey: 'notifications:lowStock.body',
  parameters: { medicineName: { en: 'Panadol Extra', ar: 'بنادول إكسترا' }, sellableQty: 4, reorderMin: 20 }, entity: { type: 'Medicine', id: 'm1' }, status: 'Unread', createdAt: '2026-12-24T08:00:00Z',
};
const cash: Notification = {
  id: 'n2', type: 'CASH_VARIANCE_ABOVE_THRESHOLD', branchId: 'b1', severity: 'Warning', titleKey: 'notifications:cashVarianceAboveThreshold.title', bodyKey: 'notifications:cashVarianceAboveThreshold.body',
  parameters: { cashierName: 'علي', variance: '-75.50', businessDate: '2026-12-23' }, entity: { type: 'User', id: 'u2' }, status: 'Read', createdAt: '2026-12-23T20:00:00Z',
};

function serve(rows: Notification[], unread = rows.filter((n) => n.status === 'Unread').length) {
  api.on('GET /notifications', () => ({ body: { items: rows, nextCursor: null } }));
  api.on('GET /notifications/unread-count', () => ({ body: { total: unread, byBranch: {} } }));
}

describe('bell (US-10-13-AC1, US-10-13-AC3)', () => {
  it('asks for the unread count every minute', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    serve([], 3);
    openAs('/', reader);
    expect(await screen.findByRole('button', { name: 'Notifications, 3 unread' })).toBeInTheDocument();
    expect(api.sent('GET /notifications/unread-count')).toHaveLength(1);

    serve([], 120);
    await act(() => vi.advanceTimersByTimeAsync(60_000));
    expect(await screen.findByText('99+')).toBeInTheDocument();
    expect(api.sent('GET /notifications/unread-count')).toHaveLength(2);
  });

  it('is hidden without the permission', async () => {
    openAs('/', { permissions: [] });
    await screen.findByRole('heading', { level: 1 });
    expect(screen.queryByRole('button', { name: /Notifications/ })).not.toBeInTheDocument();
    expect(api.sent('GET /notifications/unread-count')).toHaveLength(0);
  });

  it('opens the latest notifications, marks one as read, and closes with Esc back on the bell', async () => {
    serve([lowStock]);
    api.on('POST /notifications/n1/read', () => {
      serve([{ ...lowStock, status: 'Read' }]);
      return { status: 204 };
    });
    openAs('/', reader, 'ar');
    await userEvent.click(await screen.findByRole('button', { name: 'الإشعارات، 1 غير مقروء' }));
    const panel = screen.getByRole('region', { name: 'الإشعارات' });
    expect(await within(panel).findByText(/Panadol Extra.*المتاح للبيع 4، وحد إعادة الطلب 20/)).toBeInTheDocument();

    await userEvent.click(within(panel).getByRole('button', { name: 'تحديد كمقروء: مخزون منخفض' }));
    const bell = await screen.findByRole('button', { name: 'الإشعارات' });
    await waitFor(() => expect(within(panel).queryByText('غير مقروء')).not.toBeInTheDocument());
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('region', { name: 'الإشعارات' })).not.toBeInTheDocument();
    expect(bell).toHaveFocus();
  });
});

describe('notification page', () => {
  it('names the medicine in the language of the user when the pharmacy chose that', async () => {
    api.on('GET /settings/organization', () => ({ body: { items: [{ key: 'MedicineNameDisplay', value: 'UiLanguagePrimary' }] } }));
    serve([lowStock]);
    openAs('/notifications', reader, 'ar');
    expect(await screen.findByText(/بنادول إكسترا.*المتاح للبيع 4/)).toBeInTheDocument();
  });

  it('formats the values, links only to pages that exist, filters and dismisses', async () => {
    serve([lowStock, cash]);
    api.on('POST /notifications/n2/dismiss', () => {
      serve([lowStock]);
      return { status: 204 };
    });
    openAs('/notifications', reader);
    expect(await screen.findByRole('link', { name: 'Large cash difference' })).toHaveAttribute('href', '/settings/users/u2');
    expect(screen.queryByRole('link', { name: 'Low stock' })).not.toBeInTheDocument();
    expect(screen.getByText(/on 23\/12\/2026: the difference is -EGP\s75\.50/)).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Dismiss: Large cash difference' }));
    await waitFor(() => expect(screen.queryByRole('link', { name: 'Large cash difference' })).not.toBeInTheDocument());

    await userEvent.selectOptions(screen.getByLabelText('Status'), 'Unread');
    await waitFor(() => expect(api.sent('GET /notifications').at(-1)?.url.search).toBe('?status=Unread'));
  });
});

// US-10-15-AC1, FR-10-035
it('a digest says how many of which kind, and opens them', async () => {
  const digest = { id: 'd1', type: 'DIGEST', branchId: null, severity: 'Information', titleKey: 'notifications:digest.title', bodyKey: 'notifications:digest.body', parameters: { itemCount: 3, types: [{ type: 'LOW_STOCK', count: 2 }, { type: 'NEAR_EXPIRY', count: 1 }] }, entity: { type: 'NotificationDigest', id: 'g1' }, status: 'Read', createdAt: '2026-12-24T06:00:00Z' };
  api.on('GET /notifications', ({ url }) => ({ body: { items: url.searchParams.get('digest') === 'g1' ? [] : [digest], nextCursor: null } }));
  api.on('GET /notifications/unread-count', () => ({ body: { total: 0, byBranch: {} } }));
  openAs('/notifications', { permissions: ['notifications.read'] });
  expect(await screen.findByText(/Low stock \(2\).*\(1\)/)).toBeInTheDocument();
  await userEvent.click(screen.getByRole('link', { name: 'Notifications of the last day' }));
  expect(await screen.findByRole('heading', { name: 'Notifications of one day' })).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'All notifications' })).toHaveAttribute('href', '/notifications');
});
