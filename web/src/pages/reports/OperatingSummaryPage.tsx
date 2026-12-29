import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { useSeveralBranches } from '../../auth/session';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { CheckboxField } from '../../ui/Field';
import { Amount, ReportTable } from './ReportTable';

interface OperatingLine {
  line: string;
  amount: number;
}

/** The lines that were calculated from those above them. */
const RESULTS = ['netSales', 'grossProfit', 'contributionAfterExpenses', 'netCashFlow'];

/** From net sales to what is left after expenses and losses (US-09-21). */
export function OperatingSummaryPage() {
  const { t } = useTranslation('reports');
  const { branchId } = useParams() as { branchId: string };
  const { get, set } = useUrlFilters();
  const several = useSeveralBranches();
  const all = several && get('all') === 'true';
  return (
    <ReportTable<OperatingLine, object>
      branchId={branchId}
      path={all ? '/reports/operating-summary' : undefined}
      ofBranch={!all}
      report="operating-summary"
      title={t('operating.title')}
      help={t('operating.help')}
      rowId={(r) => r.line}
      columns={() => [
        { header: t('operating.line'), cell: (r) => (RESULTS.includes(r.line) ? <strong>{t(`operating.lines.${r.line}`)}</strong> : t(`operating.lines.${r.line}`)) },
        { header: t('operating.amount'), numeric: true, cell: (r) => (RESULTS.includes(r.line) ? <strong><Amount value={r.amount} /></strong> : <Amount value={r.amount} />) },
      ]}
    >
      {several && <CheckboxField label={t('aging.allBranches')} checked={all} onChange={(e) => set({ all: e.target.checked ? 'true' : '' })} />}
    </ReportTable>
  );
}
