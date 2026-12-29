import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch, withQuery } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatMoney } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useUrlFilters } from '../../lib/useUrlFilters';
import { ButtonLink } from '../../ui/Button';
import { DataTable, Pagination, type Page } from '../../ui/DataTable';
import { SelectField, TextField } from '../../ui/Field';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { METHODS, SOURCES, STATUSES, expensesKey, expensesPage, expensesPath, useExpenseCategories, type Expense } from './expenses';
import { ExpenseStatus } from './ExpenseStatus';

const FILTERS = ['from', 'to', 'categoryId', 'status', 'paymentMethod', 'paymentSource', 'page'];

/** The expenses of a branch, newest first (US-09-14). */
export function ExpensesPage() {
  const { t } = useTranslation('expenses');
  const { branchId } = useParams() as { branchId: string };
  const format = useFormatSettings();
  const { get, set } = useUrlFilters();
  const manages = useCan('finance.expenses.manage');
  const filters = Object.fromEntries(FILTERS.map((name) => [name, get(name)]));
  const categories = useExpenseCategories(manages);
  const expenses = useQuery({
    queryKey: [...expensesKey(branchId), 'list', filters],
    queryFn: () => apiFetch<Page<Expense>>(withQuery(expensesPath(branchId), filters)),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
  const choice = (name: string, label: string, options: { value: string; text: string }[]) => (
    <SelectField label={label} value={get(name)} onChange={(e) => set({ [name]: e.target.value })}>
      <option value="">{t('common:all')}</option>
      {options.map((o) => (
        <option key={o.value} value={o.value}>
          {o.text}
        </option>
      ))}
    </SelectField>
  );
  return (
    <>
      <PageHeader title={t('title')} description={t('help')}>
        {manages && (
          <>
            <ButtonLink to="/expense-categories" variant="secondary">
              {t('categories.title')}
            </ButtonLink>
            <ButtonLink to={`${expensesPage(branchId)}/new`}>{t('new')}</ButtonLink>
          </>
        )}
      </PageHeader>
      <div role="search" className="mb-4 grid items-start gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {manages && choice('categoryId', t('category'), (categories.data?.items ?? []).map((c) => ({ value: c.id, text: localName(c, format.language) })))}
        {choice('status', t('common:status'), STATUSES.map((s) => ({ value: s, text: t(`statuses.${s}`) })))}
        {choice('paymentSource', t('source'), SOURCES.map((s) => ({ value: s, text: t(`sources.${s}`) })))}
        {choice('paymentMethod', t('method'), METHODS.map((m) => ({ value: m, text: t(`methods.${m}`) })))}
        <TextField label={t('from')} type="date" max={get('to')} value={get('from')} onChange={(e) => set({ from: e.target.value })} />
        <TextField label={t('to')} type="date" min={get('from')} value={get('to')} onChange={(e) => set({ to: e.target.value })} />
      </div>
      <QueryView query={expenses}>
        {(page) => (
          <>
            <DataTable
              caption={t('title')}
              rows={page.items}
              empty={t('empty')}
              columns={[
                { header: t('date'), cell: (e) => <bdi>{formatDate(e.expenseDate, format)}</bdi> },
                {
                  header: t('description'),
                  cell: (e) => (
                    <Link to={`${expensesPage(branchId)}/${e.id}`} className="text-accent underline">
                      <bdi>{e.description}</bdi>
                    </Link>
                  ),
                },
                { header: t('category'), cell: (e) => <bdi>{localName(e.category, format.language)}</bdi> },
                { header: t('source'), cell: (e) => t(`sources.${e.paymentSource}`) },
                { header: t('method'), cell: (e) => t(`methods.${e.paymentMethod}`) },
                { header: t('common:status'), cell: (e) => <ExpenseStatus status={e.status} /> },
                { header: t('amount'), numeric: true, cell: (e) => <bdi>{formatMoney(e.amount, format)}</bdi> },
              ]}
            />
            <Pagination page={page} onPage={(number) => set({ page: String(number) })} />
          </>
        )}
      </QueryView>
    </>
  );
}
