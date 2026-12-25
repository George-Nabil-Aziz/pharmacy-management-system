import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { RETURN_STATUSES, returnsKey, returnsPage, returnsPath, type ReturnListItem } from './returns';
import { ReturnStatus } from './ReturnStatus';

const FILTERS = ['status', 'from', 'to', 'page'];

/** The returns of a branch, newest first; the ones that wait are what a manager has to decide (US-06-22). */
export function ReturnsPage() {
  const { t } = useTranslation('returns');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const canInspect = useCan('sales.returns.inspect');
  const { get, set } = useUrlFilters();
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const returns = useQuery({
    queryKey: [...returnsKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<ReturnListItem>>(withQuery(returnsPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  return (
    <>
      <PageHeader title={t('title')} description={t('startHelp')}>
        {canInspect && (
          <ButtonLink to={`${returnsPage(branchId)}/inspection`} variant="secondary">
            {t('inspection')}
          </ButtonLink>
        )}
      </PageHeader>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-3">
        <SelectField label={t('common:status')} value={get('status')} onChange={(e) => set({ status: e.target.value })}>
          <option value="">{t('common:all')}</option>
          {RETURN_STATUSES.map((s) => (
            <option key={s} value={s}>
              {t(`statuses.${s}`)}
            </option>
          ))}
        </SelectField>
        <TextField label={t('from')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <QueryView query={returns}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                {
                  header: t('number'),
                  cell: (r) => (
                    <Link to={`${returnsPage(branchId)}/${r.id}`} className="text-accent underline">
                      {r.returnNumber ? <bdi dir="ltr">{r.returnNumber}</bdi> : t('noNumber')}
                    </Link>
                  ),
                },
                { header: t('common:status'), cell: (r) => <ReturnStatus status={r.status} /> },
                { header: t('invoice'), cell: (r) => <bdi dir="ltr">{r.invoiceNumber}</bdi> },
                { header: t('date'), cell: (r) => <bdi>{formatDate(r.businessDate, format)}</bdi> },
                { header: t('createdBy'), cell: (r) => <bdi>{r.createdByName}</bdi> },
                { header: t('refundTotal'), numeric: true, cell: (r) => <bdi>{formatMoney(r.refundTotal, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(next) => set({ page: String(next) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
