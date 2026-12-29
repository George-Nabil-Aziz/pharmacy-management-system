import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { SelectField } from '../../ui/Field';
import { useReportColumns } from './columns';
import type { CategoryRef, MedicineRef } from './reports';
import { ReportTable } from './ReportTable';

interface Idle {
  medicine?: MedicineRef;
  category?: CategoryRef;
  onHand: number;
  onHandPacks: number | null;
  costValue: number;
  /** Null when it was never sold here. */
  lastSaleDate: string | null;
  daysSinceSale: number | null;
}

const DAYS = [30, 60, 90, 180, 365];
const USUAL = 90;

/** Stock that nobody bought for a while, the most expensive first (US-09-22). */
export function SlowMovingPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const of = useReportColumns<Idle & { id: string }>();
  return (
    <ReportTable<Idle>
      branchId={branchId}
      report="analytics/slow-moving"
      title={t('slow.title')}
      help={t('slow.help')}
      ofPeriod={false}
      filters={['slowMovingDays']}
      rowId={(r) => r.medicine!.id}
      columns={(totals) => [
        of.medicine,
        of.category,
        of.count(t('stock.onHand'), 'onHand', (r) => r.onHand, totals.onHand),
        { header: t('slow.packs'), sort: 'onHandPacks', numeric: true, cell: (r) => <bdi>{formatNumber(r.onHandPacks!, format)}</bdi> },
        of.amount(t('expiry.costValue'), 'costValue', (r) => r.costValue, totals.costValue),
        { header: t('slow.lastSale'), sort: 'lastSaleDate', cell: (r) => (r.lastSaleDate ? <bdi>{formatDate(r.lastSaleDate, format)}</bdi> : t('slow.never')) },
        { header: t('slow.daysSince'), sort: 'daysSinceSale', numeric: true, cell: (r) => (r.daysSinceSale === null ? '—' : <bdi>{formatNumber(r.daysSinceSale, format)}</bdi>) },
      ]}
    >
      <SelectField label={t('slow.days')} value={get('slowMovingDays') || USUAL} onChange={(e) => set({ slowMovingDays: Number(e.target.value) === USUAL ? '' : e.target.value })}>
        {DAYS.map((days) => (
          <option key={days} value={days}>
            {t('slow.lastDays', { days: formatNumber(days, format) })}
          </option>
        ))}
      </SelectField>
    </ReportTable>
  );
}
