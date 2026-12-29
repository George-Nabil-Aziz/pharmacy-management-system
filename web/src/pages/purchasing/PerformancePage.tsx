import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { DataTable } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { PeriodFields, PeriodShown } from './Period';
import { purchasingKey, type PerformanceList } from './purchasing';

/** How well each supplier delivers to the branch (US-05-23). */
export function PerformancePage() {
  const { t } = useTranslation('purchasing');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canOpen = useCan('procurement.suppliers.read');
  const { get } = useUrlFilters();
  const period = { from: get('from'), to: get('to') };
  const performance = useQuery({
    queryKey: [...purchasingKey(branchId), 'performance', period],
    queryFn: () => apiFetch<PerformanceList>(withQuery(`/branches/${branchId}/supplier-performance`, period)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const percent = (value: number | null) => (value === null ? '—' : <bdi dir="ltr">{`${formatNumber(value, format)}%`}</bdi>);
  const count = (part: number, whole: number) => whole > 0 && <span className="block text-sm text-muted">{t('performance.of', { part: formatNumber(part, format), whole: formatNumber(whole, format) })}</span>;
  return (
    <>
      <PageHeader title={t('performance.title')} description={t('performance.help')} />
      <div role="search" className="mb-4 grid max-w-xl items-start gap-4 sm:grid-cols-2">
        <PeriodFields />
      </div>
      <QueryView query={performance}>
        {(list) => (
          <>
            <PeriodShown period={list} />
            <DataTable
              caption={t('performance.title')}
              rows={list.items.map((p) => ({ ...p, id: p.supplier.id }))}
              empty={t('performance.empty')}
              columns={[
                {
                  header: t('supplier'),
                  cell: (p) =>
                    canOpen ? (
                      <Link to={`/suppliers/${p.id}`} className="text-accent underline">
                        <bdi>{localName(p.supplier, format.language)}</bdi>
                      </Link>
                    ) : (
                      <bdi>{localName(p.supplier, format.language)}</bdi>
                    ),
                },
                { header: t('receipts'), numeric: true, cell: (p) => formatNumber(p.receiptCount, format) },
                {
                  header: t('performance.onTime'),
                  numeric: true,
                  cell: (p) => (
                    <>
                      {percent(p.onTimePercent)}
                      {count(p.onTimeOrders, p.datedOrders)}
                    </>
                  ),
                },
                {
                  header: t('performance.fillRate'),
                  numeric: true,
                  cell: (p) => (
                    <>
                      {percent(p.fillRatePercent)}
                      {count(p.receivedPacks, p.orderedPacks)}
                    </>
                  ),
                },
                { header: t('performance.priceVariance'), numeric: true, cell: (p) => percent(p.priceVariancePercent) },
                { header: t('performance.returnRate'), numeric: true, cell: (p) => percent(p.returnRatePercent) },
              ]}
            />
            <dl className="mt-4 space-y-1 text-sm text-muted">
              {['onTime', 'fillRate', 'priceVariance', 'returnRate'].map((name) => (
                <div key={name}>
                  <dt className="inline font-medium">{t(`performance.${name}`)}: </dt>
                  <dd className="inline">{t(`performance.meaning.${name}`)}</dd>
                </div>
              ))}
            </dl>
          </>
        )}
      </QueryView>
    </>
  );
}
