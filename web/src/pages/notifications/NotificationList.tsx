import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDateTime } from '../../lib/format';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { useNotificationActions, useNotificationText, type Notification } from './notifications';

const TONES = { Information: 'neutral', Warning: 'warning', Critical: 'danger' } as const;

export function NotificationList({ rows }: { rows: Notification[] }) {
  const { t } = useTranslation('notifications');
  const format = useFormatSettings();
  const text = useNotificationText();
  const entityPath = useEntityPath();
  const action = useNotificationActions();
  if (rows.length === 0) return <p className="p-6 text-center text-muted">{t('empty')}</p>;
  return (
    <>
      <ErrorAlert error={action.error} />
      <ul className="divide-y divide-line">
        {rows.map((n) => {
          const { title, body } = text(n);
          const page = entityPath(n.entity, n.branchId);
          return (
            <li key={n.id} className="space-y-2 p-4">
              <p className="flex flex-wrap items-center gap-2">
                <span className={n.status === 'Unread' ? 'font-semibold' : ''}>
                  {page ? (
                    <Link to={page} className="text-accent underline" onClick={() => n.status === 'Unread' && action.mutate(`${n.id}/read`)}>
                      {title}
                    </Link>
                  ) : (
                    title
                  )}
                </span>
                {n.severity !== 'Information' && <Badge tone={TONES[n.severity]}>{t(`severities.${n.severity}`)}</Badge>}
                {n.status === 'Unread' && <Badge tone="good">{t('statuses.Unread')}</Badge>}
              </p>
              <p>{body}</p>
              <div className="flex flex-wrap items-center gap-2 text-sm">
                <bdi className="me-auto text-muted">{formatDateTime(n.createdAt, format)}</bdi>
                {n.status === 'Unread' && (
                  <Button variant="quiet" disabled={action.isPending} aria-label={t('markReadOf', { title })} onClick={() => action.mutate(`${n.id}/read`)}>
                    {t('markRead')}
                  </Button>
                )}
                {n.status !== 'Dismissed' && (
                  <Button variant="quiet" disabled={action.isPending} aria-label={t('dismissOf', { title })} onClick={() => action.mutate(`${n.id}/dismiss`)}>
                    {t('dismiss')}
                  </Button>
                )}
              </div>
            </li>
          );
        })}
      </ul>
    </>
  );
}
