import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ErrorAlert } from '../../ui/Alert';
import { Badge } from '../../ui/Badge';
import { Button } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { useUserNames } from '../users/users';
import type { ReconciliationRun } from './stock';

const RUNS = '/inventory/reconciliation-runs';

/** The checks of all balances against their movements, and a check on demand (US-04-18). */
export function ReconciliationPage() {
  const { t } = useTranslation('stock');
  const format = useFormatSettings();
  const navigate = useNavigate();
  const userName = useUserNames();
  const allBranches = useSession((s) => s.me!.allBranches); // the server starts a check only for them
  const { get, set } = useUrlFilters();
  const page = get('page');
  const runs = useQuery({
    queryKey: ['org', 'reconciliation', 'list', page],
    queryFn: () => apiFetch<Page<ReconciliationRun>>(withQuery(RUNS, { page })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const start = useMutation({ mutationFn: () => apiFetch<ReconciliationRun>(RUNS, { method: 'POST' }), onSuccess: (run) => navigate(`/stock/reconciliation/${run.id}`) });
  return (
    <>
      <PageHeader title={t('reconciliation.title')} description={t('reconciliation.help')}>
        {allBranches && (
          <Button busy={start.isPending} onClick={() => start.mutate()}>
            {t('reconciliation.start')}
          </Button>
        )}
      </PageHeader>
      <div className="mb-4 empty:hidden">
        <ErrorAlert error={start.error} />
      </div>
      <QueryView query={runs}>
        {(list) => (
          <>
            <DataTable
              caption={t('reconciliation.title')}
              rows={list.items}
              empty={t('reconciliation.empty')}
              columns={[
                {
                  header: t('reconciliation.runAt'),
                  cell: (r) => (
                    <Link to={`/stock/reconciliation/${r.id}`} className="text-accent underline">
                      <bdi>{formatDateTime(r.runAt, format)}</bdi>
                    </Link>
                  ),
                },
                { header: t('card.businessDate'), cell: (r) => <bdi>{formatDate(r.businessDate, format)}</bdi> },
                { header: t('reconciliation.requestedBy'), cell: (r) => (r.requestedBy === null ? t('reconciliation.nightly') : <bdi>{userName?.(r.requestedBy) ?? t('reconciliation.onDemand')}</bdi>) },
                { header: t('reconciliation.batchesChecked'), numeric: true, cell: (r) => formatNumber(r.batchesChecked, format) },
                { header: t('reconciliation.openFindings'), cell: (r) => <Badge tone={r.openFindings > 0 ? 'danger' : 'good'}>{formatNumber(r.openFindings, format)}</Badge> },
                { header: t('reconciliation.newFindings'), numeric: true, cell: (r) => formatNumber(r.newFindings, format) },
              ]}
            />
            <Pagination page={list} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
