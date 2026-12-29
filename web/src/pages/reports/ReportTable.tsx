import { keepPreviousData, useMutation, useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetch, hasCode, withQuery } from '../../api/client';
import { apiFetchBlob } from '../../api/files';
import { formatAmount, formatDate, formatDateTime } from '../../lib/format';
import { saveFile } from '../../lib/saveFile';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable, Pagination, type Column } from '../../ui/DataTable';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ExportStarted } from '../exports/ExportStarted';
import type { FileExport } from '../exports/exports';
import { PeriodFilter } from './PeriodFilter';
import { reportsKey, reportsPath, useCanExport, type ReportPage } from './reports';
import { usePeriod } from './usePeriod';

interface Props<Row, Totals> {
  branchId: string;
  /** Path of the report below `/reports`. */
  report: string;
  /** Path of the API, for a report that is not below `/reports` of the branch. */
  path?: string;
  /** False when `path` shows all branches together. */
  ofBranch?: boolean;
  title: string;
  /** What the figures mean. */
  help: string;
  /** False for a report of the present stock. */
  ofPeriod?: boolean;
  /** Names of its own filters in the address, which the API calls the same. */
  filters?: string[];
  /** The controls of these filters. */
  children?: ReactNode;
  /** The index tells apart rows that are equal, such as two lines of one document with the same batch. */
  rowId: (row: Row, index: number) => string;
  columns: (totals: Totals, rows: Row[]) => Column<Row & { id: string }>[];
  /** Figures of the whole report that are no column. */
  summary?: (totals: Totals) => ReactNode;
}

/** What every report shows: period and filters, the rows with their totals, and the file, also one made in the background (US-09-01, US-09-18, US-09-19). */
export function ReportTable<Row extends object, Totals = Row>({ branchId, report, path = `${reportsPath(branchId)}/${report}`, ofBranch = true, title, help, ofPeriod = true, filters = [], children, rowId, columns, summary }: Props<Row, Totals>) {
  const { t } = useTranslation('reports');
  const format = useFormatSettings();
  const canExport = useCanExport();
  const { get, set } = useUrlFilters();
  const period = usePeriod();
  const wanted: Record<string, string> = { ...(ofPeriod ? period : {}), ...Object.fromEntries([...filters, 'sort'].map((name) => [name, get(name)])) };
  const query = useQuery({
    queryKey: [...reportsKey(branchId), path, wanted, get('page')],
    queryFn: () => apiFetch<ReportPage<Row, Totals>>(withQuery(path, { ...wanted, page: get('page') })),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const download = useMutation({
    mutationFn: async ({ meta }: ReportPage<Row, Totals>) => {
      const file = await apiFetchBlob(withQuery(path, { ...wanted, format: 'csv', lang: format.language }));
      saveFile(file, `${[meta.report, ...(meta.from && meta.to ? [meta.from, meta.to] : [meta.asOf ?? meta.businessDate])].join('-')}.csv`);
    },
  });
  const inBackground = useMutation({
    mutationFn: () => {
      const chosen = Object.fromEntries(Object.entries(wanted).filter(([, value]) => value !== ''));
      return apiFetch<FileExport>('/report-exports', { method: 'POST', body: { reportType: report, branchId: ofBranch ? branchId : null, parameters: { ...chosen, lang: format.language }, format: 'csv' } });
    },
  });
  const tooLarge = [query.error, download.error].some((e) => hasCode(e, 'REPORTS.RANGE_REQUIRES_EXPORT') || hasCode(e, 'REPORTS.QUERY_TIMEOUT'));
  return (
    <>
      <PageHeader title={title} description={help}>
        {canExport && (
          <Button variant="secondary" busy={download.isPending} disabled={!query.data || query.isPlaceholderData} onClick={() => query.data && download.mutate(query.data)}>
            {t('download')}
          </Button>
        )}
      </PageHeader>
      {(ofPeriod || children) && (
        <div role="search" className="mb-4 grid items-end gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {ofPeriod && <PeriodFilter shown={query.data?.meta} />}
          {children}
        </div>
      )}
      <div className="mb-4 space-y-3 empty:hidden">
        <ErrorAlert error={download.error} />
        <ErrorAlert error={inBackground.error} />
        {inBackground.isSuccess && <ExportStarted />}
        {canExport && tooLarge && !inBackground.isSuccess && (
          <Button variant="secondary" busy={inBackground.isPending} onClick={() => inBackground.mutate()}>
            {t('inBackground')}
          </Button>
        )}
      </div>
      <QueryView query={query}>
        {(page) => (
          <>
            {page.meta.from && page.meta.to && (
              <p className="mb-3">
                <bdi>{t('period', { from: formatDate(page.meta.from, format), to: formatDate(page.meta.to, format) })}</bdi>
              </p>
            )}
            {summary && <div className="mb-4">{summary(page.totals)}</div>}
            <DataTable caption={title} rows={page.items.map((row, i) => ({ ...row, id: rowId(row, i) }))} empty={t('empty')} columns={columns(page.totals, page.items)} totalLabel={t('total')} sort={get('sort')} onSort={(sort) => set({ sort })} />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
            <p className="mt-3 text-sm text-muted">{t('asOf', { currency: page.meta.currency, time: formatDateTime(page.meta.dataAsOf, format) })}</p>
          </>
        )}
      </QueryView>
    </>
  );
}

/** An amount in the currency named below the table; a dash when there is none. */
export function Amount({ value, decimals = 2 }: { value: number | null; decimals?: 2 | 4 }) {
  const format = useFormatSettings();
  if (value === null) return '—';
  return <bdi className={value < 0 ? 'whitespace-nowrap text-danger' : 'whitespace-nowrap'}>{formatAmount(value, format, decimals)}</bdi>;
}
