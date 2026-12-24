import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import type { Column } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { Facts } from '../../ui/Section';
import { GroupBy } from './GroupBy';
import { STOCK_CLASSES, useMedicineLink, type StockValue } from './reports';
import { Amount, ReportTable } from './ReportTable';
import { StockClass } from './StockClass';

type Row = StockValue & { id: string };

/** The fields of `classes` in the order of STOCK_CLASSES. */
const FIELDS = ['sellable', 'doNotSellWindow', 'expired', 'quarantined'] as const;

/** What the present stock cost (US-09-08). */
export function StockValuePage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicine = useMedicineLink();
  const { get, set } = useUrlFilters();
  const groupBy = get('groupBy') || 'batch';
  const byMedicine: Column<Row> = { header: t('groups.medicine'), sort: 'medicineNameEn', cell: (r) => r.medicine && <MedicineName {...medicine(r.medicine)} /> };
  const byCategory: Column<Row> = { header: t('groups.category'), sort: 'categoryNameEn', cell: (r) => r.category && <bdi>{localName(r.category, format.language)}</bdi> };
  const batch: Column<Row>[] = [
    { header: t('stock.batch'), sort: 'batchNumber', cell: (r) => <bdi dir="ltr">{r.batch?.batchNumber}</bdi> },
    { header: t('stock.expiryDate'), sort: 'expiryDate', cell: (r) => r.batch && <bdi>{formatDate(r.batch.expiryDate, format)}</bdi> },
    { header: t('stock.class'), sort: 'class', cell: (r) => r.batch && <StockClass value={r.batch.class} /> },
    { header: t('stock.unitCost'), sort: 'unitCost', numeric: true, cell: (r) => r.batch && <Amount value={r.batch.unitCost} decimals={4} /> },
  ];
  const columns = (totals: StockValue): Column<Row>[] => [
    groupBy === 'category' ? byCategory : byMedicine,
    ...(groupBy === 'batch' ? batch : []),
    { header: t('stock.onHand'), sort: 'onHand', numeric: true, cell: (r) => formatNumber(r.onHand, format), total: formatNumber(totals.onHand, format) },
    { header: t('stock.reserved'), sort: 'reserved', numeric: true, cell: (r) => formatNumber(r.reserved, format), total: formatNumber(totals.reserved, format) },
    { header: t('stock.value'), sort: 'value', numeric: true, cell: (r) => <Amount value={r.value} />, total: <Amount value={totals.value} /> },
    ...(groupBy === 'batch'
      ? []
      : FIELDS.map((field, i): Column<Row> => ({ header: t(`classes.${STOCK_CLASSES[i]}`), sort: field, numeric: true, cell: (r) => r.classes && <Amount value={r.classes[field]} />, total: totals.classes && <Amount value={totals.classes[field]} /> }))),
  ];
  return (
    <ReportTable<StockValue>
      branchId={branchId}
      report="inventory/valuation"
      title={t('stock.title')}
      help={t('stock.help')}
      ofPeriod={false}
      filters={['groupBy', 'class']}
      rowId={(r) => r.batch?.id ?? r.medicine?.id ?? r.category!.id}
      columns={columns}
      summary={(totals) =>
        groupBy === 'batch' && totals.classes && <Facts items={FIELDS.map((field, i) => ({ label: t(`classes.${STOCK_CLASSES[i]}`), value: <Amount value={totals.classes![field]} /> }))} />
      }
    >
      <GroupBy options={['batch', 'medicine', 'category']} />
      <SelectField label={t('stock.class')} value={get('class')} onChange={(e) => set({ class: e.target.value })}>
        <option value="">{t('common:all')}</option>
        {STOCK_CLASSES.map((c) => (
          <option key={c} value={c}>
            {t(`classes.${c}`)}
          </option>
        ))}
      </SelectField>
    </ReportTable>
  );
}
