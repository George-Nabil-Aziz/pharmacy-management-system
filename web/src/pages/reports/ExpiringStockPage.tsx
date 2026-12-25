import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import type { Column } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { Facts, Section } from '../../ui/Section';
import { useMedicineLink, type ExpiringStock } from './reports';
import { Amount, ReportTable } from './ReportTable';
import { StockClass } from './StockClass';

type Row = ExpiringStock & { id: string };

interface Totals {
  expired: ExpiringStock;
  nearExpiry: ExpiringStock;
}

const WINDOWS = [30, 60, 90, 180, 365, 730];

/** Stock that has expired or expires soon (US-09-10). */
export function ExpiringStockPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicine = useMedicineLink();
  const { get, set } = useUrlFilters();
  const columns = (): Column<Row>[] => [
    { header: t('expiry.section'), sort: 'section', cell: (r) => <Badge tone={r.section === 'Expired' ? 'danger' : 'warning'}>{t(`expiry.sections.${r.section}`)}</Badge> },
    { header: t('groups.medicine'), sort: 'medicineNameEn', cell: (r) => r.medicine && <MedicineName {...medicine(r.medicine)} /> },
    { header: t('stock.batch'), sort: 'batchNumber', cell: (r) => <bdi dir="ltr">{r.batch?.batchNumber}</bdi> },
    { header: t('stock.expiryDate'), sort: 'expiryDate', cell: (r) => r.batch && <bdi>{formatDate(r.batch.expiryDate, format)}</bdi> },
    { header: t('expiry.daysToExpiry'), sort: 'daysToExpiry', numeric: true, cell: (r) => <bdi>{formatNumber(r.daysToExpiry!, format)}</bdi> },
    { header: t('stock.class'), sort: 'class', cell: (r) => r.batch && <StockClass value={r.batch.class} /> },
    { header: t('stock.onHand'), sort: 'onHand', numeric: true, cell: (r) => formatNumber(r.onHand, format) },
    { header: t('expiry.costValue'), sort: 'costValue', numeric: true, cell: (r) => <Amount value={r.costValue} /> },
    { header: t('expiry.retailValue'), sort: 'retailValue', numeric: true, cell: (r) => <Amount value={r.retailValue} /> },
  ];
  const totalsOf = (of: ExpiringStock) => (
    <Section title={t(`expiry.sections.${of.section}`)}>
      <Facts
        items={[
          { label: t('stock.onHand'), value: formatNumber(of.onHand, format) },
          { label: t('expiry.costValue'), value: <Amount value={of.costValue} /> },
          { label: t('expiry.retailValue'), value: <Amount value={of.retailValue} /> },
        ]}
      />
    </Section>
  );
  return (
    <ReportTable<ExpiringStock, Totals>
      branchId={branchId}
      report="inventory/near-expiry"
      title={t('expiry.title')}
      help={t('expiry.help')}
      ofPeriod={false}
      filters={['days']}
      rowId={(r) => r.batch!.id}
      columns={columns}
      summary={(totals) => (
        <div className="grid gap-x-6 lg:grid-cols-2">
          {totalsOf(totals.expired)}
          {totalsOf(totals.nearExpiry)}
        </div>
      )}
    >
      <SelectField label={t('expiry.days')} value={get('days')} onChange={(e) => set({ days: e.target.value })}>
        <option value="">{t('expiry.branchSetting')}</option>
        {WINDOWS.map((days) => (
          <option key={days} value={days}>
            {t('expiry.within', { days: formatNumber(days, format) })}
          </option>
        ))}
      </SelectField>
    </ReportTable>
  );
}
