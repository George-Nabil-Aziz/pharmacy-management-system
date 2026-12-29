import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { SelectField } from '../../ui/Field';
import { Bars } from './Bars';
import { useReportColumns } from './columns';
import { GRANULARITIES } from './reports';
import { ReportTable } from './ReportTable';

interface Trend {
  from: string;
  to: string;
  netSales: number;
  previousNetSales: number;
  /** Null when there was nothing to compare with. */
  changePct: number | null;
}

/** Net sales per day, week or month beside the same dates a year before (US-09-22). */
export function SalesTrendPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const of = useReportColumns<Trend & { id: string }>();
  return (
    <ReportTable<Trend>
      branchId={branchId}
      report="analytics/sales-trend"
      title={t('trend.title')}
      help={t('trend.help')}
      filters={['granularity']}
      rowId={(r) => r.from}
      columns={(totals, rows) => {
        const max = Math.max(...rows.map((r) => Math.max(r.netSales, r.previousNetSales)));
        return [
          { header: t('date'), sort: 'from', cell: (r) => <bdi>{r.from === r.to ? formatDate(r.from, format) : t('period', { from: formatDate(r.from, format), to: formatDate(r.to, format) })}</bdi> },
          of.amount(t('sales.netSales'), 'netSales', (r) => r.netSales, totals.netSales),
          of.amount(t('trend.previous'), 'previousNetSales', (r) => r.previousNetSales, totals.previousNetSales),
          of.percent(t('trend.change'), 'changePct', (r) => r.changePct, totals.changePct),
          { header: t('trend.bars'), cell: (r) => <Bars values={[r.netSales, r.previousNetSales]} max={max} /> },
        ];
      }}
    >
      <SelectField label={t('groupBy')} value={get('granularity') || GRANULARITIES[0]} onChange={(e) => set({ granularity: e.target.value === GRANULARITIES[0] ? '' : e.target.value })}>
        {GRANULARITIES.map((g) => (
          <option key={g} value={g}>
            {t(`trend.granularities.${g}`)}
          </option>
        ))}
      </SelectField>
    </ReportTable>
  );
}
