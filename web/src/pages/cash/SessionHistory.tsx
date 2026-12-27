import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { formatDateTime, formatMoney, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { QueryView } from '../../ui/QueryView';
import { Section } from '../../ui/Section';
import { useUserList } from '../users/users';
import { cashKey, cashPage, cashPath, type CashSession } from './cash';
import { SessionStatus } from './SessionStatus';
import { Variance } from './Variance';

/** All sessions of the branch, newest first. */
export function SessionHistory({ branchId }: { branchId: string }) {
  const { t } = useTranslation('cash');
  const format = useFormatSettings();
  const users = useUserList();
  const { get, set } = useUrlFilters();
  const filters = { status: get('status'), userId: get('userId'), from: get('from'), to: get('to'), page: get('page') };
  const sessions = useQuery({
    queryKey: [...cashKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<CashSession>>(withQuery(cashPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const money = (value: number | undefined) => value !== undefined && <bdi>{formatMoney(value, format)}</bdi>;
  return (
    <Section title={t('history')}>
      <div role="search" className="mb-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <SelectField label={t('common:status')} value={filters.status} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          <option value="Open">{t('statuses.Open')}</option>
          <option value="Closed">{t('statuses.Closed')}</option>
        </SelectField>
        {users && (
          <SelectField label={t('cashier')} value={filters.userId} onChange={(e) => set({ userId: e.target.value })}>
            <option value="">{t('common:all')}</option>
            {users.map((u) => (
              <option key={u.id} value={u.id}>
                {u.fullName}
              </option>
            ))}
          </SelectField>
        )}
        <TextField label={t('from')} type="date" value={filters.from} max={filters.to} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" value={filters.to} min={filters.from} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <QueryView query={sessions}>
        {(page) => (
          <>
            <DataTable
              caption={t('history')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('openedAt'),
                  cell: (s) => (
                    <Link to={`${cashPage(branchId)}/${s.id}`} className="text-accent underline">
                      <bdi>{formatDateTime(s.openedAt, format)}</bdi>
                    </Link>
                  ),
                },
                { header: t('cashier'), cell: (s) => <bdi>{s.userName}</bdi> },
                { header: t('common:status'), cell: (s) => <SessionStatus session={s} /> },
                { header: t('closedAt'), cell: (s) => s.closing && <bdi>{formatDateTime(s.closing.closedAt, format)}</bdi> },
                { header: t('expectedCash'), numeric: true, cell: (s) => money(s.closing?.expectedCash) },
                { header: t('countedCash'), numeric: true, cell: (s) => money(s.closing?.countedCash) },
                { header: t('variance'), numeric: true, cell: (s) => s.closing && <Variance value={s.closing.variance} /> },
                { header: t('refusedCounts'), numeric: true, cell: (s) => s.refusedCounts > 0 && <bdi className="text-warning">{formatNumber(s.refusedCounts, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </Section>
  );
}
