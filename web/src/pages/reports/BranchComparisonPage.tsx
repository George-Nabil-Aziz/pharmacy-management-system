import { useTranslation } from 'react-i18next';
import { useActiveBranch } from '../../auth/session';
import { useReportColumns } from './columns';
import { ReportTable } from './ReportTable';

interface BranchRow {
  /** Missing in the totals. */
  branch?: { id: string; code: string; name: string };
  netSales: number;
  saleCount: number;
  averageBasket: number | null;
  grossProfit: number;
  grossMarginPct: number | null;
  expenses: number;
  writeOffLoss: number;
  contributionAfterExpenses: number;
  closingInventoryValue: number;
  nearExpiryValue: number;
  cashVarianceTotal: number;
  share: number | null;
}

/** The branches of the user side by side (US-09-21). */
export function BranchComparisonPage() {
  const { t } = useTranslation('reports');
  const branch = useActiveBranch();
  const of = useReportColumns<BranchRow & { id: string }>();
  return (
    <ReportTable<BranchRow>
      branchId={branch!.id}
      path="/reports/branch-comparison"
      ofBranch={false}
      report="branch-comparison"
      title={t('comparison.title')}
      help={t('comparison.help')}
      rowId={(r) => r.branch!.id}
      columns={(totals) => [
        { header: t('comparison.branch'), sort: 'branchName', cell: (r) => <bdi>{r.branch!.name}</bdi> },
        of.amount(t('sales.netSales'), 'netSales', (r) => r.netSales, totals.netSales),
        of.percent(t('share'), 'share', (r) => r.share, totals.share),
        of.count(t('sales.saleCount'), 'saleCount', (r) => r.saleCount, totals.saleCount),
        of.amount(t('sales.averageBasket'), 'averageBasket', (r) => r.averageBasket, totals.averageBasket),
        of.amount(t('profit.grossProfit'), 'grossProfit', (r) => r.grossProfit, totals.grossProfit),
        of.percent(t('profit.grossMarginPct'), 'grossMarginPct', (r) => r.grossMarginPct, totals.grossMarginPct),
        of.amount(t('operating.lines.expenses'), 'expenses', (r) => r.expenses, totals.expenses),
        of.amount(t('operating.lines.writeOffLoss'), 'writeOffLoss', (r) => r.writeOffLoss, totals.writeOffLoss),
        of.amount(t('operating.lines.contributionAfterExpenses'), 'contributionAfterExpenses', (r) => r.contributionAfterExpenses, totals.contributionAfterExpenses),
        of.amount(t('comparison.closingInventoryValue'), 'closingInventoryValue', (r) => r.closingInventoryValue, totals.closingInventoryValue),
        of.amount(t('comparison.nearExpiryValue'), 'nearExpiryValue', (r) => r.nearExpiryValue, totals.nearExpiryValue),
        of.amount(t('comparison.cashVarianceTotal'), 'cashVarianceTotal', (r) => r.cashVarianceTotal, totals.cashVarianceTotal),
      ]}
    />
  );
}
