import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Alert } from '../../ui/Alert';
import { SelectField } from '../../ui/Field';
import { useReportColumns } from './columns';
import type { BatchRef, MedicineRef } from './reports';
import { ReportTable } from './ReportTable';

interface Forecast {
  medicine?: MedicineRef;
  batch?: BatchRef;
  daysToExpiry: number | null;
  onHand: number;
  averageDailySales: number | null;
  unsoldUnits: number;
  expectedLoss: number;
}

const WINDOWS = [30, 60, 90, 180, 365, 730];

/** What will probably expire before it is sold. Always called an estimate (US-09-22, FR-09-050). */
export function ExpiryForecastPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const of = useReportColumns<Forecast & { id: string }>();
  return (
    <ReportTable<Forecast>
      branchId={branchId}
      report="analytics/expiry-forecast"
      title={t('forecast.title')}
      help={t('forecast.help')}
      ofPeriod={false}
      filters={['days']}
      rowId={(r) => r.batch!.id}
      summary={() => <Alert tone="warning">{t('forecast.estimate')}</Alert>}
      columns={(totals) => [
        of.medicine,
        { header: t('stock.batch'), sort: 'batchNumber', cell: (r) => <bdi dir="ltr">{r.batch?.batchNumber}</bdi> },
        { header: t('stock.expiryDate'), sort: 'expiryDate', cell: (r) => r.batch && <bdi>{formatDate(r.batch.expiryDate, format)}</bdi> },
        { header: t('expiry.daysToExpiry'), sort: 'daysToExpiry', numeric: true, cell: (r) => <bdi>{formatNumber(r.daysToExpiry!, format)}</bdi> },
        of.count(t('stock.onHand'), 'onHand', (r) => r.onHand, totals.onHand),
        { header: t('forecast.perDay'), sort: 'averageDailySales', numeric: true, cell: (r) => <bdi>{formatNumber(r.averageDailySales!, format)}</bdi> },
        of.count(t('forecast.unsold'), 'unsoldUnits', (r) => r.unsoldUnits, totals.unsoldUnits),
        of.amount(t('forecast.loss'), 'expectedLoss', (r) => r.expectedLoss, totals.expectedLoss),
      ]}
    >
      <SelectField label={t('expiry.days')} value={get('days')} onChange={(e) => set({ days: e.target.value })}>
        <option value="">{t('common:all')}</option>
        {WINDOWS.map((days) => (
          <option key={days} value={days}>
            {t('expiry.within', { days: formatNumber(days, format) })}
          </option>
        ))}
      </SelectField>
    </ReportTable>
  );
}
