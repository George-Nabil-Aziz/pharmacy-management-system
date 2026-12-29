import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { formatDate, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { Badge } from '../../ui/Badge';
import type { Column } from '../../ui/DataTable';
import { SelectField } from '../../ui/Field';
import { Facts } from '../../ui/Section';
import { METHODS, REPORTED, expensesPage, type Expense } from '../expenses/expenses';
import { GroupBy } from './GroupBy';
import { Amount, ReportTable } from './ReportTable';

interface ExpenseRow {
  /** Missing for a category. */
  entry?: { expenseId: string; kind: 'Expense' | 'Reversal'; businessDate: string; description: string; referenceNumber: string | null; paymentMethod: Expense['paymentMethod']; paymentSource: Expense['paymentSource']; byName: string };
  category: Expense['category'];
  count: number;
  /** Negative for a reversal. */
  amount: number;
}

interface Totals {
  count: number;
  amount: number;
  categories: ExpenseRow[];
}

type Row = ExpenseRow & { id: string };

/** What was spent, by document or category (US-09-14). */
export function ExpensesReportPage() {
  const { t } = useTranslation(['reports', 'expenses']);
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const opens = useCan('finance.expenses.manage');
  const byCategory = get('groupBy') === 'category';
  const category: Column<Row> = { header: t('expenses:category'), sort: format.language === 'ar' ? 'categoryNameAr' : 'categoryNameEn', cell: (r) => <bdi>{localName(r.category, format.language)}</bdi> };
  const amount = (totals: Totals): Column<Row> => ({ header: t('expenses:amount'), sort: 'amount', numeric: true, cell: (r) => <Amount value={r.amount} />, total: <Amount value={totals.amount} /> });
  const columns = (totals: Totals): Column<Row>[] =>
    byCategory
      ? [category, { header: t('expenses:count'), sort: 'count', numeric: true, cell: (r) => formatNumber(r.count, format), total: formatNumber(totals.count, format) }, amount(totals)]
      : [
          { header: t('date'), sort: 'businessDate', cell: (r) => <bdi>{formatDate(r.entry!.businessDate, format)}</bdi> },
          {
            header: t('expenses:description'),
            sort: 'description',
            cell: (r) => (
              <>
                {opens ? (
                  <Link to={`${expensesPage(branchId)}/${r.entry!.expenseId}`} className="text-accent underline">
                    <bdi>{r.entry!.description}</bdi>
                  </Link>
                ) : (
                  <bdi>{r.entry!.description}</bdi>
                )}{' '}
                {r.entry!.kind === 'Reversal' && <Badge tone="danger">{t('expenses:statuses.Reversed')}</Badge>}
              </>
            ),
          },
          category,
          { header: t('expenses:source'), sort: 'paymentSource', cell: (r) => t(`expenses:sources.${r.entry!.paymentSource}`) },
          { header: t('expenses:method'), sort: 'paymentMethod', cell: (r) => t(`expenses:methods.${r.entry!.paymentMethod}`) },
          { header: t('expenses:by'), sort: 'byName', cell: (r) => <bdi>{r.entry!.byName}</bdi> },
          amount(totals),
        ];
  const choice = (name: string, label: string, values: readonly string[], text: (value: string) => string) => (
    <SelectField label={label} value={get(name)} onChange={(e) => set({ [name]: e.target.value })}>
      <option value="">{t('common:all')}</option>
      {values.map((v) => (
        <option key={v} value={v}>
          {text(v)}
        </option>
      ))}
    </SelectField>
  );
  return (
    <ReportTable<ExpenseRow, Totals>
      branchId={branchId}
      report="expenses"
      title={t('expensesReport.title')}
      help={t('expensesReport.help')}
      filters={['groupBy', 'status', 'paymentMethod']}
      rowId={(r) => (r.entry ? `${r.entry.expenseId}/${r.entry.kind}` : r.category.id)}
      columns={columns}
      summary={(totals) => !byCategory && totals.categories.length > 1 && <Facts items={totals.categories.map((c) => ({ label: localName(c.category, format.language), value: <Amount value={c.amount} /> }))} />}
    >
      <GroupBy options={['expense', 'category']} />
      {choice('status', t('common:status'), REPORTED, (s) => t(`expenses:statuses.${s}`))}
      {choice('paymentMethod', t('expenses:method'), METHODS, (m) => t(`expenses:methods.${m}`))}
    </ReportTable>
  );
}
