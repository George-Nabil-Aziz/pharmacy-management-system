import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { apiFetch, withQuery } from '../../api/client';
import { createLiveConnection } from '../../api/liveConnection';
import { useLive } from '../../stores/live';
import { NOTIFICATIONS, type Notification, type UnreadCount } from './notifications';

/** Waits before each new try, the last one for ever (FR-10-031). */
const DELAYS = [0, 2_000, 10_000, 30_000];
/** A line that was up for this long was a good one: the next try starts at once again. */
const STABLE = 30_000;

/** Keeps the line open for as long as somebody is signed in. Returns the newest notification that arrived meanwhile. */
export function useLiveNotifications(): Notification | null {
  const queries = useQueryClient();
  const [newest, setNewest] = useState<Notification | null>(null);

  useEffect(() => {
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let close = () => {};
    let attempt = 0;
    let lastCursor: string | undefined;

    const arrived = (items: Notification[]) => {
      if (items.length === 0) return;
      lastCursor = items[0].cursor;
      setNewest(items[0]);
    };

    /** What came while there was no line. The lists are read again as well, so nothing depends on these messages. */
    const catchUp = async () => {
      void queries.invalidateQueries({ queryKey: NOTIFICATIONS });
      const known = lastCursor;
      const { items } = await apiFetch<{ items: Notification[] }>(withQuery('/notifications', { since: known, limit: known ? 100 : 1 }));
      if (stopped) return;
      if (known) arrived(items);
      else lastCursor = items[0]?.cursor; // the start: these are not new
    };

    const connect = async () => {
      let since = 0;
      const again = () => {
        if (stopped) return; // a late end of this line says nothing about the one that somebody else has opened since
        useLive.setState({ connected: false });
        if (since > 0 && Date.now() - since > STABLE) attempt = 0;
        timer = setTimeout(() => void connect(), DELAYS[Math.min(attempt++, DELAYS.length - 1)]);
      };
      try {
        const line = await createLiveConnection();
        if (stopped) return;
        close = () => void line.stop();
        /** What still arrives after the user has signed out belongs to nobody. */
        const on = <T,>(name: string, handler: (payload: T) => void) => line.on(name, (payload: T) => void (stopped || handler(payload)));
        on('ready', () => {
          since = Date.now();
          useLive.setState({ connected: true });
          void catchUp().catch(() => undefined); // the lists show their own errors
        });
        on('notificationCreated', (item: Notification) => {
          arrived([item]);
          void queries.invalidateQueries({ queryKey: [...NOTIFICATIONS, 'list'] });
        });
        on('notificationStatusChanged', () => void queries.invalidateQueries({ queryKey: [...NOTIFICATIONS, 'list'] }));
        on('unreadCountChanged', (count: UnreadCount) => queries.setQueryData([...NOTIFICATIONS, 'unread'], count));
        line.onclose(again);
        await line.start();
      } catch {
        again();
      }
    };

    void connect();
    return () => {
      stopped = true;
      clearTimeout(timer);
      close();
      useLive.setState({ connected: false });
    };
  }, [queries]);

  return newest;
}
