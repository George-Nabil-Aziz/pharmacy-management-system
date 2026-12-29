import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { STATUSES, stocktakesKey, stocktakesPage, stocktakesPath, type Stocktake } from './stocktakes';
import { StocktakeStatus } from './StocktakeStatus';

/** The stocktakes of a branch, newest first (US-04-23). */
export function StocktakesPage() {
  const { t } = useTranslation('stocktakes');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canCount = useCan('inventory.stocktakes.manage');
  const { get, set } = useUrlFilters();
  const filters = { status: get('status'), page: get('page') };
  const stocktakes = useQuery({
    queryKey: [...stocktakesKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<Stocktake>>(withQuery(stocktakesPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')} description={t('help')}>
        {canCount && <ButtonLink to={`${stocktakesPage(branchId)}/new`}>{t('new')}</ButtonLink>}
      </PageHeader>
      <div role="search" className="mb-4 max-w-xs">
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
      </div>
      <QueryView query={stocktakes}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (s) => (
                    <Link to={`${stocktakesPage(branchId)}/${s.id}`} className="whitespace-nowrap text-accent underline">
                      {s.number ? <bdi dir="ltr">{s.number}</bdi> : t('draftOf', { date: formatDate(s.createdAt, format) })}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (s) => <StocktakeStatus status={s.status} /> },
                { header: t('type'), cell: (s) => t(`types.${s.type}`) },
                { header: t('startedAt'), cell: (s) => s.startedAt && <bdi>{formatDateTime(s.startedAt, format)}</bdi> },
                { header: t('batches'), numeric: true, cell: (s) => formatNumber(s.lineCount, format) },
                { header: t('open'), numeric: true, cell: (s) => formatNumber(s.openCount, format) },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
