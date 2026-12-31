import { useTranslation } from 'react-i18next';
import { useCursorList } from '../../lib/useCursorList';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ErrorAlert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { NotificationList } from './NotificationList';
import { NOTIFICATIONS, NOTIFICATION_TYPES, useNotificationActions, useUnreadCount, type Notification } from './notifications';

/** All notifications of the user (US-10-13). */
export function NotificationsPage() {
  const { t } = useTranslation('notifications');
  const { get, set } = useUrlFilters();
  const digest = get('digest');
  const filters = { status: get('status'), type: get('type'), digest };
  const list = useCursorList<Notification>([...NOTIFICATIONS, 'list'], '/notifications', filters);
  const unread = useUnreadCount().data?.total ?? 0;
  const action = useNotificationActions();
  return (
    <>
      <PageHeader title={t(digest ? 'digest.contents' : 'title')}>
        {digest ? (
          <ButtonLink to="/notifications" variant="secondary">
            {t('digest.back')}
          </ButtonLink>
        ) : (
          <Button variant="secondary" disabled={unread === 0} busy={action.isPending} onClick={() => action.mutate('read-all')}>
            {t('markAllRead')}
          </Button>
        )}
      </PageHeader>
      <ErrorAlert error={action.error} />
      <div className="mb-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SelectField label={t('status')} value={filters.status} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('notDismissed')}</option>
          {['Unread', 'Read', 'Dismissed'].map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        <SelectField label={t('type')} value={filters.type} onChange={(e) => set({ type: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {Object.entries(NOTIFICATION_TYPES).map(([type, name]) => (
            <option key={type} value={type}>
              {t(`${name}.title`)}
            </option>
          ))}
        </SelectField>
      </div>
      <QueryView query={list}>
        {(rows) => (
          <div className="rounded-md border border-line bg-surface">
            <NotificationList rows={rows} />
          </div>
        )}
      </QueryView>
      <LoadMore query={list} />
    </>
  );
}
