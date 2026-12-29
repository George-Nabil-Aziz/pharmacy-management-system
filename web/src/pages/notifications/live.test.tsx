import { act, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { api, openAs, stubApi } from '../../test/app';
import { live } from '../../test/live';
import { useLive } from '../../stores/live';
import { NOTIFICATIONS, type Notification } from './notifications';

stubApi();
beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
});
afterEach(() => vi.useRealTimers());

const reader = { permissions: ['notifications.read'] };
const lowStock = (id: string): Notification => ({
  id, type: 'LOW_STOCK', branchId: 'b1', severity: 'Warning', titleKey: 'notifications:lowStock.title', bodyKey: 'notifications:lowStock.body',
  parameters: { medicineName: { en: 'Panadol', ar: null }, sellableQty: 4, reorderMin: 20 }, entity: null, status: 'Unread', createdAt: '2026-12-24T08:00:00Z', cursor: `c-${id}`,
});

function serve(rows: Notification[]) {
  api.on('GET /notifications', () => ({ body: { items: rows, nextCursor: null } }));
  api.on('GET /notifications/unread-count', () => ({ body: { total: rows.length, byBranch: {} } }));
}
const wait = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));
const counts = () => api.sent('GET /notifications/unread-count').length;

async function connected() {
  await waitFor(() => expect(live.lines).toHaveLength(1));
  await act(async () => live.lines[0].accept());
  await waitFor(() => expect(api.sent('GET /notifications')).toHaveLength(1));
}

describe('open line (US-10-12-AC1)', () => {
  it('shows a new notification at once, says its title, and stops asking every minute', async () => {
    serve([]);
    openAs('/', reader);
    await connected();
    await wait(1000);
    const asked = counts();

    act(() => {
      live.lines[0].send('notificationCreated', lowStock('n1'));
      live.lines[0].send('unreadCountChanged', { total: 1, byBranch: { b1: 1 } });
    });
    expect(await screen.findByRole('button', { name: 'Notifications, 1 unread' })).toBeInTheDocument();
    expect(screen.getByText('New notification: Low stock')).toHaveAttribute('role', 'status');
    await wait(120_000);
    expect(counts()).toBe(asked);

    act(() => live.lines[0].send('unreadCountChanged', { total: 0, byBranch: {} })); // read on another page
    expect(await screen.findByRole('button', { name: 'Notifications' })).toBeInTheDocument();
  });

  it('tries again after 0, 2, 10, 30 and every 30 seconds, asks every minute meanwhile, and reads what it missed', async () => {
    serve([lowStock('n1')]);
    openAs('/', reader);
    await connected();
    expect(api.sent('GET /notifications')[0].url.search).toBe('?limit=1');
    expect(screen.queryByText(/New notification/)).not.toBeInTheDocument(); // it was there before
    await wait(31_000);

    serve([lowStock('n3'), lowStock('n2'), lowStock('n1')]);
    act(() => live.lines[0].closed());
    for (const [i, delay] of [0, 2_000, 10_000, 30_000, 30_000].entries()) {
      if (delay > 0) {
        await wait(delay - 200);
        expect(live.lines).toHaveLength(i + 1);
      }
      await wait(400);
      expect(live.lines).toHaveLength(i + 2);
      if (i < 4) await act(async () => live.lines[i + 1].refuse());
    }
    expect(counts()).toBeGreaterThan(1); // more than a minute has passed

    await act(async () => live.lines[5].accept());
    await waitFor(() => expect(api.sent('GET /notifications')).toHaveLength(2));
    expect(api.sent('GET /notifications')[1].url.search).toBe('?since=c-n1&limit=100');
    expect(await screen.findByText('New notification: Low stock')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Notifications, 3 unread' })).toBeInTheDocument();
  });

  it('does not hurry when the server hangs up at once', async () => {
    serve([]);
    openAs('/', reader);
    await connected();
    act(() => live.lines[0].closed());
    await wait(100);
    expect(live.lines).toHaveLength(2);
    await act(async () => live.lines[1].accept());
    act(() => live.lines[1].closed());
    await wait(1_500);
    expect(live.lines).toHaveLength(2);
    await wait(700);
    expect(live.lines).toHaveLength(3);
  });

  it('ignores what still comes over the line of somebody who has left', async () => {
    serve([]);
    const first = openAs('/', reader);
    await connected();
    first.unmount();
    openAs('/', reader);
    await waitFor(() => expect(live.lines).toHaveLength(2));
    await act(async () => live.lines[1].accept());
    expect(useLive.getState().connected).toBe(true);

    act(() => {
      live.lines[0].send('unreadCountChanged', { total: 7, byBranch: {} });
      live.lines[0].send('notificationCreated', lowStock('n9'));
      live.lines[0].closed();
    });
    expect(useLive.getState().connected).toBe(true);
    expect(first.queries.getQueryData<{ total: number }>([...NOTIFICATIONS, 'unread'])?.total).toBe(0);
    await wait(31_000);
    expect(live.lines).toHaveLength(2);
  });

  it('hangs up when the user signs out, and is not opened without the permission (US-10-12-AC3)', async () => {
    serve([]);
    api.on('POST /auth/logout', () => ({ status: 204 }));
    const page = openAs('/', reader);
    await connected();
    screen.getByRole('button', { name: 'Sign out' }).click();
    await waitFor(() => expect(live.lines[0].stop).toHaveBeenCalled());
    await wait(60_000);
    expect(live.lines).toHaveLength(1);
    page.unmount();

    openAs('/', { permissions: [] });
    await screen.findByRole('heading', { level: 1 });
    expect(live.lines).toHaveLength(1);
  });
});
