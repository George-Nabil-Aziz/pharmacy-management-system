import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { formatDate, formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Column } from '../../ui/DataTable';
import type { DailySales } from './reports';
import { Amount, ReportTable } from './ReportTable';

type Row = DailySales & { id: string };

const paid = (row: DailySales, method: string, kind: 'received' | 'refunded') => row.payments.find((p) => p.method === method)?.[kind] ?? 0;

/** Sales of each business date (US-09-03). */
export function DailySalesPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const columns = (totals: DailySales): Column<Row>[] => {
    const count = (header: string, name: 'saleCount' | 'voidCount'): Column<Row> => ({ header: t(header), sort: name, numeric: true, cell: (r) => formatNumber(r[name], format), total: formatNumber(totals[name], format) });
    const amount = (name: string, value: (r: DailySales) => number | null): Column<Row> => ({ header: t(`sales.${name}`), sort: name, numeric: true, cell: (r) => <Amount value={value(r)} />, total: <Amount value={value(totals)} /> });
    return [
      { header: t('date'), sort: 'businessDate', cell: (r) => <bdi>{formatDate(r.businessDate!, format)}</bdi> },
      count('sales.saleCount', 'saleCount'),
      amount('grossSales', (r) => r.grossSales),
      amount('discounts', (r) => r.discounts),
      amount('salesReturns', (r) => r.salesReturns),
      amount('netSales', (r) => r.netSales),
      amount('netTaxCollected', (r) => r.netTaxCollected),
      amount('cashReceived', (r) => paid(r, 'Cash', 'received')),
      amount('cashRefunded', (r) => paid(r, 'Cash', 'refunded')),
      amount('cardReceived', (r) => paid(r, 'Card', 'received')),
      amount('cardRefunded', (r) => paid(r, 'Card', 'refunded')),
      amount('averageBasket', (r) => r.averageBasket),
      count('sales.voidCount', 'voidCount'),
      amount('voidedAmount', (r) => r.voidedAmount),
    ];
  };
  return <ReportTable<DailySales> branchId={branchId} report="sales/daily" title={t('sales.title')} help={t('sales.help')} rowId={(r) => r.businessDate!} columns={columns} />;
}
