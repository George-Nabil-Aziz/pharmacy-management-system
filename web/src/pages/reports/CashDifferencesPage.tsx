import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import type { Column } from '../../ui/DataTable';
import { CheckboxField, SelectField } from '../../ui/Field';
import { Facts } from '../../ui/Section';
import { Variance } from '../cash/Variance';
import { useUserList } from '../users/users';
import { reportsPage, type CashDifference } from './reports';
import { Amount, ReportTable } from './ReportTable';

type Row = CashDifference & { id: string };

/** Expected and counted cash of the closed sessions (US-09-07). */
export function CashDifferencesPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const users = useUserList();
  const { get, set } = useUrlFilters();
  const columns = (totals: CashDifference): Column<Row>[] => [
    {
      header: t('cash.businessDate'),
      sort: 'businessDate',
      cell: ({ session }) =>
        session && (
          <Link to={`${reportsPage(branchId)}/cash-sessions/${session.id}`} className="text-accent underline">
            <bdi>{formatDate(session.businessDate, format)}</bdi>
          </Link>
        ),
    },
    { header: t('cash.cashier'), sort: 'cashierName', cell: ({ session }) => <bdi>{session?.cashierName}</bdi> },
    { header: t('cash.openedAt'), sort: 'openedAt', cell: ({ session }) => session && <bdi>{formatDateTime(session.openedAt, format)}</bdi> },
    { header: t('cash.closedAt'), sort: 'closedAt', cell: ({ session }) => session && <bdi>{formatDateTime(session.closedAt, format)}</bdi> },
    { header: t('cash.closedBy'), cell: ({ session }) => <bdi>{session?.closedByName}</bdi> },
    { header: t('cash.expectedCash'), sort: 'expectedCash', numeric: true, cell: (r) => <Amount value={r.expectedCash} />, total: <Amount value={totals.expectedCash} /> },
    { header: t('cash.countedCash'), sort: 'countedCash', numeric: true, cell: (r) => <Amount value={r.countedCash} />, total: <Amount value={totals.countedCash} /> },
    { header: t('cash.variance'), sort: 'absVariance', numeric: true, cell: (r) => <Variance value={r.variance} />, total: <Variance value={totals.variance} /> },
    {
      header: t('cash.refusedCounts'),
      sort: 'refusedCounts',
      numeric: true,
      cell: ({ session }) => session !== undefined && session.refusedCounts > 0 && <bdi className="text-warning">{formatNumber(session.refusedCounts, format)}</bdi>,
    },
    { header: t('cash.note'), cell: ({ session }) => <bdi>{session?.varianceNote}</bdi> },
  ];
  return (
    <ReportTable<CashDifference>
      branchId={branchId}
      report="cash-reconciliation"
      title={t('cash.title')}
      help={t('cash.help')}
      filters={['cashierUserId', 'nonZeroOnly']}
      rowId={(r) => r.session!.id}
      columns={columns}
      summary={(totals) => (
        <Facts
          items={[
            { label: t('cash.shortages'), value: <Amount value={totals.shortages} /> },
            { label: t('cash.overages'), value: <Amount value={totals.overages} /> },
          ]}
        />
      )}
    >
      {users && (
        <SelectField label={t('cash.cashier')} value={get('cashierUserId')} onChange={(e) => set({ cashierUserId: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {users.map((u) => (
            <option key={u.id} value={u.id}>
              {u.fullName}
            </option>
          ))}
        </SelectField>
      )}
      <CheckboxField label={t('cash.nonZeroOnly')} checked={get('nonZeroOnly') === 'true'} onChange={(e) => set({ nonZeroOnly: e.target.checked ? 'true' : '' })} />
    </ReportTable>
  );
}
