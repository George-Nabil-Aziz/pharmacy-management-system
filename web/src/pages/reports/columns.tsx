import { useTranslation } from 'react-i18next';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Column } from '../../ui/DataTable';
import { MedicineName } from '../../ui/MedicineName';
import { useMedicineLink, type CategoryRef, type MedicineRef } from './reports';
import { Amount } from './ReportTable';

interface Grouped {
  medicine?: MedicineRef;
  category?: CategoryRef;
  businessDate?: string;
}

/** Columns that several reports have. `T` is a row of the report. */
export function useReportColumns<T extends object>() {
  const { t } = useTranslation('reports');
  const format = useFormatSettings();
  const medicine = useMedicineLink();
  const group = (row: T): Grouped => row;
  const percent = (value: number | null) => (value === null ? '—' : <bdi>{t('percent', { value: formatNumber(value, format) })}</bdi>);
  return {
    medicine: { header: t('groups.medicine'), sort: 'medicineNameEn', cell: (r) => group(r).medicine && <MedicineName {...medicine(group(r).medicine!)} /> } satisfies Column<T>,
    category: { header: t('groups.category'), sort: 'categoryNameEn', cell: (r) => group(r).category && <bdi>{localName(group(r).category!, format.language)}</bdi> } satisfies Column<T>,
    day: { header: t('date'), sort: 'businessDate', cell: (r) => group(r).businessDate && <bdi>{formatDate(group(r).businessDate!, format)}</bdi> } satisfies Column<T>,
    /** `totals` is missing when the column has no sum. */
    amount: (header: string, sort: string, value: (r: T) => number | null, total?: number | null): Column<T> => ({ header, sort, numeric: true, cell: (r) => <Amount value={value(r)} />, ...(total === undefined ? {} : { total: <Amount value={total} /> }) }),
    count: (header: string, sort: string, value: (r: T) => number, total?: number): Column<T> => ({ header, sort, numeric: true, cell: (r) => <bdi>{formatNumber(value(r), format)}</bdi>, ...(total === undefined ? {} : { total: <bdi>{formatNumber(total, format)}</bdi> }) }),
    percent: (header: string, sort: string, value: (r: T) => number | null, total: number | null): Column<T> => ({ header, sort, numeric: true, cell: (r) => percent(value(r)), total: percent(total) }),
    formatPercent: percent,
  };
}
