import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import { cashKey } from '../cash/cash';
import { REASON, expensesKey, expensesPath, type Expense } from './expenses';
import { ExpenseFiles } from './ExpenseFiles';
import { ExpenseStatus } from './ExpenseStatus';

/** One expense with its receipts, and its reversal (US-09-14, US-09-15). */
export function ExpensePage() {
  const { branchId, expenseId } = useParams() as { branchId: string; expenseId: string };
  const query = useQuery({ queryKey: [...expensesKey(branchId), 'detail', expenseId], queryFn: () => apiFetch<Expense>(`${expensesPath(branchId)}/${expenseId}`), staleTime: 0 });
  return <QueryView query={query}>{(expense) => <ExpenseView key={expenseId} branchId={branchId} expense={expense} />}</QueryView>;
}

function ExpenseView({ branchId, expense: e }: { branchId: string; expense: Expense }) {
  const { t } = useTranslation('expenses');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const entityPath = useEntityPath();
  const mayTakeCash = useCan('finance.cash.manage');
  const keyFor = useIdempotencyKey();
  const [message, setMessage] = useState(useHistoryMessage());
  const [reversing, setReversing] = useState(false);
  const fromDrawer = e.paymentSource === 'CashDrawer';
  const changed = (expense: Expense) => {
    queries.setQueryData([...expensesKey(branchId), 'detail', e.id], expense);
    void queries.invalidateQueries({ queryKey: [...expensesKey(branchId), 'list'] });
  };
  const session = (id: string | null) => {
    const path = id && entityPath({ type: 'CashSession', id }, branchId);
    return path ? (
      <Link to={path} className="text-accent underline">
        {t('sources.CashDrawer')}
      </Link>
    ) : (
      t('sources.CashDrawer')
    );
  };
  const moment = (at: string, by: string) => (
    <>
      <bdi>{formatDateTime(at, format)}</bdi>
      <span className="block">
        <bdi>{by}</bdi>
      </span>
    </>
  );
  return (
    <>
      <PageHeader title={e.description} description={<ExpenseStatus status={e.status} />}>
        {e.status === 'Approved' && (!fromDrawer || mayTakeCash) && (
          <Button variant="danger" onClick={() => setReversing(true)}>
            {t('reverse')}
          </Button>
        )}
      </PageHeader>
      <div className="mb-4 empty:hidden">{message && <Alert>{t(`messages.${message}`)}</Alert>}</div>
      <div className="mb-8">
        <Facts
          items={[
            { label: t('amount'), value: <strong><bdi>{formatMoney(e.amount, format)}</bdi></strong> },
            { label: t('category'), value: <bdi>{localName(e.category, format.language)}</bdi> },
            { label: t('date'), value: <bdi>{formatDate(e.expenseDate, format)}</bdi> },
            { label: t('source'), value: fromDrawer ? session(e.cashSessionId) : t('sources.External') },
            { label: t('method'), value: t(`methods.${e.paymentMethod}`) },
            ...(e.referenceNumber ? [{ label: t('reference'), value: <bdi>{e.referenceNumber}</bdi> }] : []),
            { label: t('recordedAt'), value: moment(e.recordedAt, e.recordedByName) },
            ...(e.reversal
              ? [
                  { label: t('reversedAt'), value: moment(e.reversal.at, e.reversal.byName) },
                  { label: t('reversalReason'), value: <bdi>{e.reversal.reason}</bdi> },
                  ...(fromDrawer ? [{ label: t('returnedTo'), value: session(e.reversal.cashSessionId) }] : []),
                ]
              : []),
          ]}
        />
      </div>
      <Section title={t('files.title')}>
        <ExpenseFiles path={`${expensesPath(branchId)}/${e.id}`} expense={e} onChanged={changed} />
      </Section>
      {reversing && (
        <ReasonDialog
          title={t('reverse')}
          rule={REASON}
          danger
          onClose={() => setReversing(false)}
          onSubmit={async (reason) => {
            changed(await apiFetch<Expense>(`${expensesPath(branchId)}/${e.id}/reverse`, { method: 'POST', body: { reason }, idempotencyKey: keyFor({ id: e.id, reason }) }));
            void queries.invalidateQueries({ queryKey: cashKey(branchId) });
            setReversing(false);
            setMessage('reversed');
          }}
        >
          <p>{t(fromDrawer ? 'reverseDrawerHelp' : 'reverseHelp', { amount: formatMoney(e.amount, format) })}</p>
        </ReasonDialog>
      )}
    </>
  );
}
