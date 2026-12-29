import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDate, formatDateTime, formatMoney } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useEntityPath } from '../../lib/useEntityPath';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { Facts, Section } from '../../ui/Section';
import { cashKey } from '../cash/cash';
import { REASON, expensesKey, expensesPath, type Expense, useMayTakeCash } from './expenses';
import { ExpenseFiles } from './ExpenseFiles';
import { ExpenseStatus } from './ExpenseStatus';

/** One expense with its receipts, and its reversal (US-09-14, US-09-15). A large one waits for the decision of somebody else (US-09-16). */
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
  const mayTakeCash = useMayTakeCash();
  const keyFor = useIdempotencyKey();
  const [message, setMessage] = useState(useHistoryMessage());
  const [open, setOpen] = useState<'approve' | 'reject' | 'reverse' | null>(null);
  const [manages, mayApprove, userId] = [useCan('finance.expenses.manage'), useCan('finance.expenses.approve'), useSession((s) => s.me!.userId)];
  const waits = e.status === 'PendingApproval';
  const decides = waits && mayApprove && e.recordedByUserId !== userId;
  const fromDrawer = e.paymentSource === 'CashDrawer';
  const changed = (expense: Expense) => {
    queries.setQueryData([...expensesKey(branchId), 'detail', e.id], expense);
    void queries.invalidateQueries({ queryKey: [...expensesKey(branchId), 'list'] });
  };
  const act = async (action: 'approve' | 'reject' | 'reverse', body: { reason: string } | undefined, done: string) => {
    changed(await apiFetch<Expense>(`${expensesPath(branchId)}/${e.id}/${action}`, { method: 'POST', body, idempotencyKey: keyFor({ id: e.id, action, ...body }) }));
    void queries.invalidateQueries({ queryKey: cashKey(branchId) });
    setOpen(null);
    setMessage(done);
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
        {decides && (
          <>
            <Button onClick={() => setOpen('approve')}>{t('approve')}</Button>
            <Button variant="danger" onClick={() => setOpen('reject')}>
              {t('reject')}
            </Button>
          </>
        )}
        {e.status === 'Approved' && manages && (!fromDrawer || mayTakeCash) && (
          <Button variant="danger" onClick={() => setOpen('reverse')}>
            {t('reverse')}
          </Button>
        )}
      </PageHeader>
      <div className="mb-4 space-y-3 empty:hidden">
        {message && !waits && <Alert>{t(`messages.${message}`)}</Alert>}
        {waits && <Alert tone="warning">{t(e.recordedByUserId === userId ? 'waitingOwn' : 'waiting')}</Alert>}
      </div>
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
            ...(e.decision
              ? [
                  { label: t(e.status === 'Rejected' ? 'rejectedAt' : 'approvedAt'), value: moment(e.decision.at, e.decision.byName) },
                  ...(e.decision.reason ? [{ label: t('rejectionReason'), value: <bdi>{e.decision.reason}</bdi> }] : []),
                ]
              : []),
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
        <ExpenseFiles path={`${expensesPath(branchId)}/${e.id}`} expense={e} readOnly={!manages || e.status === 'Rejected'} onChanged={changed} />
      </Section>
      {open === 'approve' && (
        <ConfirmDialog title={t('approve')} confirmLabel={t('approve')} onClose={() => setOpen(null)} onConfirm={() => act('approve', undefined, 'approved')}>
          <p>{t(fromDrawer ? 'approveDrawerHelp' : 'approveHelp', { amount: formatMoney(e.amount, format), name: e.recordedByName })}</p>
        </ConfirmDialog>
      )}
      {open === 'reject' && (
        <ReasonDialog title={t('reject')} rule={REASON} danger onClose={() => setOpen(null)} onSubmit={(reason) => act('reject', { reason }, 'rejected')}>
          <p>{t('rejectHelp')}</p>
        </ReasonDialog>
      )}
      {open === 'reverse' && (
        <ReasonDialog
          title={t('reverse')}
          rule={REASON}
          danger
          onClose={() => setOpen(null)}
          onSubmit={(reason) => act('reverse', { reason }, 'reversed')}
        >
          <p>{t(fromDrawer ? 'reverseDrawerHelp' : 'reverseHelp', { amount: formatMoney(e.amount, format) })}</p>
        </ReasonDialog>
      )}
    </>
  );
}
