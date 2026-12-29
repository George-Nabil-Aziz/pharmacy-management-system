import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import type { Column } from '../../ui/DataTable';
import { useReportColumns } from './columns';
import { GroupBy } from './GroupBy';
import { ANALYSIS_GROUPS, type CategoryRef, type MedicineRef } from './reports';
import { ReportTable } from './ReportTable';

interface SalesGroup {
  medicine?: MedicineRef;
  category?: CategoryRef;
  cashier?: { id: string; name: string };
  hour?: number;
  quantitySold: number;
  /** Only of a medicine. */
  quantityPacks?: number;
  saleCount: number;
  grossSales: number;
  discounts: number;
  salesReturns: number;
  netSales: number;
  /** Null without positive net sales. */
  share: number | null;
}

interface MethodRow {
  method?: 'Cash' | 'Card';
  received: number;
  refunded: number;
  net: number;
}

/** Sales by medicine, category, cashier, hour or payment method (US-09-04). */
export function SalesAnalysisPage() {
  const { t } = useTranslation(['reports', 'sales']);
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get } = useUrlFilters();
  const of = useReportColumns<SalesGroup & { id: string }>();
  const paid = useReportColumns<MethodRow & { id: string }>();
  const groupBy = get('groupBy') || 'medicine';
  const page = { branchId, report: 'sales/analysis', title: t('analysis.title'), filters: ['groupBy'], children: <GroupBy options={ANALYSIS_GROUPS} /> };
  if (groupBy === 'paymentMethod') {
    return (
      <ReportTable<MethodRow>
        {...page}
        help={t('analysis.methodHelp')}
        rowId={(r) => r.method!}
        columns={(totals) => [
          { header: t('groups.paymentMethod'), sort: 'method', cell: (r) => t(`sales:methods.${r.method}`) },
          paid.amount(t('analysis.received'), 'received', (r) => r.received, totals.received),
          paid.amount(t('analysis.refunded'), 'refunded', (r) => r.refunded, totals.refunded),
          paid.amount(t('analysis.net'), 'net', (r) => r.net, totals.net),
        ]}
      />
    );
  }
  const hour = (value: number) => <bdi dir="ltr">{`${String(value).padStart(2, '0')}:00`}</bdi>;
  const groups: Record<string, Column<SalesGroup & { id: string }>> = {
    medicine: of.medicine,
    category: of.category,
    cashier: { header: t('groups.cashier'), sort: 'cashierName', cell: (r) => <bdi>{r.cashier?.name}</bdi> },
    hourOfDay: { header: t('groups.hourOfDay'), sort: 'hour', cell: (r) => r.hour !== undefined && hour(r.hour) },
  };
  return (
    <ReportTable<SalesGroup>
      {...page}
      help={t('analysis.help')}
      rowId={(r) => r.medicine?.id ?? r.category?.id ?? r.cashier?.id ?? String(r.hour)}
      columns={(totals) => [
        groups[groupBy] ?? of.medicine,
        of.amount(t('sales.netSales'), 'netSales', (r) => r.netSales, totals.netSales),
        of.percent(t('share'), 'share', (r) => r.share, totals.share),
        of.count(t('sales.saleCount'), 'saleCount', (r) => r.saleCount, totals.saleCount),
        of.count(t('analysis.quantity'), 'quantitySold', (r) => r.quantitySold, totals.quantitySold),
        ...(groupBy === 'medicine' ? [{ header: t('analysis.packs'), sort: 'quantityPacks', numeric: true, cell: (r: SalesGroup) => r.quantityPacks !== undefined && <bdi>{formatNumber(r.quantityPacks, format)}</bdi> }] : []),
        of.amount(t('sales.grossSales'), 'grossSales', (r) => r.grossSales, totals.grossSales),
        of.amount(t('sales.discounts'), 'discounts', (r) => r.discounts, totals.discounts),
        of.amount(t('sales.salesReturns'), 'salesReturns', (r) => r.salesReturns, totals.salesReturns),
      ]}
    />
  );
}
