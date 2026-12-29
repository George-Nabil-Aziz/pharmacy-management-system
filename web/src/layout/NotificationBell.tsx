import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatNumber } from '../lib/format';
import { useCursorList } from '../lib/useCursorList';
import { useFormatSettings } from '../lib/useFormatSettings';
import { NotificationList } from '../pages/notifications/NotificationList';
import { NOTIFICATIONS, useNotificationActions, useNotificationText, useUnreadCount, type Notification } from '../pages/notifications/notifications';
import { useLiveNotifications } from '../pages/notifications/useLiveNotifications';
import { ErrorAlert } from '../ui/Alert';
import { Button } from '../ui/Button';
import { QueryView } from '../ui/QueryView';

/** Number of unread notifications in the header, with the latest ones behind it. */
export function NotificationBell() {
  const { t } = useTranslation('notifications');
  const format = useFormatSettings();
  const unread = useUnreadCount().data?.total ?? 0;
  const newest = useLiveNotifications();
  const text = useNotificationText();
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const panelId = useId();
  const box = useRef<HTMLDivElement>(null);

  // Listens on the whole page: after an action its button is gone, and the focus with it.
  useEffect(() => {
    if (!open) return;
    const leave = (event: Event) => {
      if (!box.current?.contains(event.target as Node)) setOpen(false);
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      setOpen(false);
      button.current?.focus();
    };
    document.addEventListener('focusin', leave);
    document.addEventListener('pointerdown', leave);
    document.addEventListener('keydown', escape);
    return () => {
      document.removeEventListener('focusin', leave);
      document.removeEventListener('pointerdown', leave);
      document.removeEventListener('keydown', escape);
    };
  }, [open]);

  return (
    <div ref={box} className="relative">
      <p role="status" className="sr-only">
        {newest && t('arrived', { title: text(newest).title })}
      </p>
      <Button
        ref={button}
        variant="quiet"
        aria-expanded={open}
        aria-controls={panelId}
        aria-label={unread > 0 ? t('bell', { count: unread, number: formatNumber(unread, format) }) : t('title')}
        className="relative"
        onClick={() => setOpen(!open)}
      >
        <svg aria-hidden="true" viewBox="0 0 24 24" className="size-6" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
          <path d="M6 9a6 6 0 0 1 12 0c0 6 2 7 2 7H4s2-1 2-7M10 20a2 2 0 0 0 4 0" />
        </svg>
        {unread > 0 && (
          <span aria-hidden="true" className="absolute end-0 top-0 rounded-full bg-accent px-1.5 text-xs text-on-accent">
            {unread > 99 ? '99+' : formatNumber(unread, format)}
          </span>
        )}
      </Button>
      {open && <Panel id={panelId} canMarkAll={unread > 0} onLeave={() => setOpen(false)} />}
    </div>
  );
}

function Panel({ id, canMarkAll, onLeave }: { id: string; canMarkAll: boolean; onLeave: () => void }) {
  const { t } = useTranslation('notifications');
  const latest = useCursorList<Notification>([...NOTIFICATIONS, 'list'], '/notifications', { limit: 20 });
  const action = useNotificationActions();
  return (
    <section id={id} aria-label={t('title')} tabIndex={-1} className="z-10 mt-2 rounded-lg max-sm:fixed max-sm:inset-x-4 sm:absolute sm:end-0 sm:w-96 border border-line bg-surface shadow-lg">
      <div className="flex items-center justify-between gap-2 border-b border-line p-2">
        <Link to="/notifications" onClick={onLeave} className="px-2 text-accent underline">
          {t('showAll')}
        </Link>
        <Button variant="quiet" disabled={!canMarkAll} busy={action.isPending} onClick={() => action.mutate('read-all')}>
          {t('markAllRead')}
        </Button>
      </div>
      <ErrorAlert error={action.error} />
      <div className="max-h-[70vh] overflow-y-auto">
        <QueryView query={latest}>{(rows) => <NotificationList rows={rows} />}</QueryView>
      </div>
    </section>
  );
}
