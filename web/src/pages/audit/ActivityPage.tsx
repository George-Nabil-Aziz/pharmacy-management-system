import { useTranslation } from 'react-i18next';
import { useSession } from '../../auth/session';
import { dayIn, formatDateTime } from '../../lib/format';
import { useCursorList } from '../../lib/useCursorList';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import { ButtonLink } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { LoadMore, QueryView } from '../../ui/QueryView';
import { useUserList } from '../users/users';

interface Activity {
  id: string;
  occurredAt: string;
  branchId: string | null;
  userName: string | null;
  method: string;
  /** The template of the address, without ids. */
  route: string;
  statusCode: number;
  durationMs: number;
  ipAddress: string | null;
}

const RESULTS = { 2: 'good', 4: 'warning', 5: 'danger' } as const;

/** Every request that wanted to change something, also the refused ones (US-10-06). The last 7 days are shown until other dates are chosen. */
export function ActivityPage() {
  const { t } = useTranslation('audit');
  const format = useFormatSettings();
  const branches = useSession((s) => s.me!.branches);
  const users = useUserList();
  const { get, set } = useUrlFilters();
  const filters = { from: get('from') || dayIn(format.timeZone, -6), to: get('to') || dayIn(format.timeZone), userId: get('userId'), statusClass: get('statusClass'), branchId: get('branchId') };
  const activity = useCursorList<Activity>(['org', 'activity'], '/audit/activity', filters);
  const result = (status: number) => (status >= 500 ? 5 : status >= 400 ? 4 : 2);
  return (
    <>
      <PageHeader title={t('activity.title')} description={t('activity.help')}>
        <ButtonLink to="/audit" variant="secondary">
          {t('title')}
        </ButtonLink>
      </PageHeader>
      <div role="search" className="mb-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <TextField label={t('from')} type="date" value={filters.from} max={filters.to} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" value={filters.to} min={filters.from} onChange={(e) => set({ to: e.target.value })} />
        <SelectField label={t('outcome')} value={filters.statusClass} onChange={(e) => set({ statusClass: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {([2, 4, 5] as const).map((c) => (
            <option key={c} value={c}>
              {t(`activity.results.${c}`)}
            </option>
          ))}
        </SelectField>
        {users && (
          <SelectField label={t('actor')} value={filters.userId} onChange={(e) => set({ userId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {users.map((u) => (
              <option key={u.id} value={u.id}>
                {u.fullName}
              </option>
            ))}
          </SelectField>
        )}
        {branches.length > 1 && (
          <SelectField label={t('branch')} value={filters.branchId} onChange={(e) => set({ branchId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {branches.map((b) => (
              <option key={b.id} value={b.id}>
                {b.name}
              </option>
            ))}
          </SelectField>
        )}
      </div>
      <QueryView query={activity}>
        {(rows) => (
          <DataTable
            caption={t('activity.title')}
            rows={rows}
            empty={t('activity.empty')}
            columns={[
              { header: t('time'), cell: (a) => <bdi>{formatDateTime(a.occurredAt, format)}</bdi> },
              { header: t('actor'), cell: (a) => <bdi>{a.userName ?? t('unknownActor')}</bdi> },
              {
                header: t('activity.request'),
                cell: (a) => (
                  <code dir="ltr" className="text-sm break-all">
                    {`${a.method} ${a.route.replace('/api/v1', '')}`}
                  </code>
                ),
              },
              { header: t('outcome'), cell: (a) => <Badge tone={RESULTS[result(a.statusCode)]}>{`${t(`activity.results.${result(a.statusCode)}`)} (${a.statusCode})`}</Badge> },
              { header: t('ipAddress'), cell: (a) => <bdi dir="ltr">{a.ipAddress}</bdi> },
            ]}
          />
        )}
      </QueryView>
      <LoadMore query={activity} />
    </>
  );
}
