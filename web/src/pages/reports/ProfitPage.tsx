import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import type { Column } from '../../ui/DataTable';
import { CheckboxField } from '../../ui/Field';
import { MedicineName } from '../../ui/MedicineName';
import { GroupBy } from './GroupBy';
import { useMedicineLink, type Profit } from './reports';
import { Amount, ReportTable } from './ReportTable';

type Row = Profit & { id: string };

/** What was earned on each day, medicine or category (US-09-05). */
export function ProfitPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const medicine = useMedicineLink();
  const { get, set } = useUrlFilters();
  const groupBy = get('groupBy');
  const group: Column<Row> =
    groupBy === 'medicine'
      ? { header: t('groups.medicine'), sort: 'medicineNameEn', cell: (r) => r.medicine && <MedicineName {...medicine(r.medicine)} /> }
      : groupBy === 'category'
        ? { header: t('groups.category'), sort: 'categoryNameEn', cell: (r) => r.category && <bdi>{localName(r.category, format.language)}</bdi> }
        : { header: t('date'), sort: 'businessDate', cell: (r) => r.businessDate && <bdi>{formatDate(r.businessDate, format)}</bdi> };
  const margin = (value: number | null) => (value === null ? '—' : <bdi>{t('percent', { value: formatNumber(value, format) })}</bdi>);
  const columns = (totals: Profit): Column<Row>[] => {
    const amount = (name: 'netSales' | 'cogsSold' | 'cogsRestocked' | 'cogs' | 'grossProfit'): Column<Row> => ({ header: t(`profit.${name}`), sort: name, numeric: true, cell: (r) => <Amount value={r[name]} />, total: <Amount value={totals[name]} /> });
    return [
      group,
      amount('netSales'),
      amount('cogsSold'),
      amount('cogsRestocked'),
      amount('cogs'),
      {
        ...amount('grossProfit'),
        cell: (r) => (
          <>
            <Amount value={r.grossProfit} /> {r.negativeMargin && <Badge tone="danger">{t('profit.loss')}</Badge>}
          </>
        ),
      },
      { header: t('profit.grossMarginPct'), sort: 'grossMarginPct', numeric: true, cell: (r) => margin(r.grossMarginPct), total: margin(totals.grossMarginPct) },
    ];
  };
  return (
    <ReportTable<Profit>
      branchId={branchId}
      report="profit"
      title={t('profit.title')}
      help={t('profit.help')}
      filters={['groupBy', 'negativeOnly']}
      rowId={(r) => r.businessDate ?? r.medicine?.id ?? r.category!.id}
      columns={columns}
    >
      <GroupBy options={['day', 'medicine', 'category']} />
      <CheckboxField label={t('profit.negativeOnly')} checked={get('negativeOnly') === 'true'} onChange={(e) => set({ negativeOnly: e.target.checked ? 'true' : '' })} />
    </ReportTable>
  );
}
