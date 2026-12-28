import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useCan, useSession } from '../../auth/session';
import { formatDateTime, formatMoney } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useHistoryMessage } from '../../lib/useHistoryMessage';
import { Alert } from '../../ui/Alert';
import { Button, ButtonLink } from '../../ui/Button';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import { Facts } from '../../ui/Section';
import { useUnconfirmed } from '../pos/useUnconfirmed';
import { cashKey, cashPage, cashPath, type CashReport, type CashSession } from './cash';
import { CashMovementDialog } from './CashMovementDialog';
import { PrintReport } from './PrintReport';
import { ReportView } from './ReportView';
import { SessionStatus } from './SessionStatus';

/** One cash session with its report (US-06-09, US-06-10). */
export function CashSessionPage() {
  const { branchId, sessionId } = useParams() as { branchId: string; sessionId: string };
  const session = useQuery({ queryKey: [...cashKey(branchId), 'detail', sessionId], queryFn: () => apiFetch<CashSession>(`${cashPath(branchId)}/${sessionId}`), staleTime: 0 });
  return <QueryView query={session}>{(data) => <SessionView key={sessionId} branchId={branchId} session={data} />}</QueryView>;
}

function SessionView({ branchId, session }: { branchId: string; session: CashSession }) {
  const { t } = useTranslation('cash');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const userId = useSession((s) => s.me!.userId);
  const [canManage, canMoveCash] = [useCan('sales.cash-sessions.manage'), useCan('finance.cash.manage')];
  const unconfirmed = useUnconfirmed('cash-movement', branchId, session.id);
  const open = session.status === 'Open';
  // A movement without a known result comes first, also after the page was loaded again.
  const [moving, setMoving] = useState(open && canMoveCash && unconfirmed.waiting !== null);
  const [message, setMessage] = useState(useHistoryMessage());
  const own = session.userId === userId;
  const page = `${cashPage(branchId)}/${session.id}`;
  // The owner of an open session never sees a report: it would show what the count should be.
  const mayRead = !open || (canManage && !own);
  const report = useQuery({
    queryKey: [...cashKey(branchId), 'report', session.id],
    queryFn: () => apiFetch<CashReport>(`${cashPath(branchId)}/${session.id}/report`),
    enabled: mayRead,
    staleTime: 0,
  });
  return (
    <>
      <div className="print:hidden">
        <PageHeader title={t('sessionOf', { name: session.userName })} description={<SessionStatus session={session} />}>
          {open && canMoveCash && (
            <Button variant="secondary" onClick={() => setMoving(true)}>
              {t('move')}
            </Button>
          )}
          {open && own && <ButtonLink to={`${page}/close`}>{t('close')}</ButtonLink>}
          {open && !own && canManage && (
            <ButtonLink to={`${page}/close`} variant="danger">
              {t('forceClose')}
            </ButtonLink>
          )}
          {report.data && <PrintReport />}
        </PageHeader>
        <div className="mb-4 empty:hidden">{message && <Alert>{t(`messages.${message}`)}</Alert>}</div>
        {!mayRead && (
          <div className="space-y-4">
            <Facts
              items={[
                { label: t('openedAt'), value: <bdi>{formatDateTime(session.openedAt, format)}</bdi> },
                { label: t('openingFloat'), value: <bdi>{formatMoney(session.openingFloat, format)}</bdi> },
              ]}
            />
            <p className="text-muted">{t('reportAfterClose')}</p>
          </div>
        )}
      </div>
      {mayRead && <QueryView query={report}>{(data) => <ReportView branchId={branchId} report={data} readAt={report.dataUpdatedAt} />}</QueryView>}
      {moving && (
        <CashMovementDialog
          path={`${cashPath(branchId)}/${session.id}/movements`}
          unconfirmed={unconfirmed}
          onClose={() => setMoving(false)}
          onSaved={() => {
            setMoving(false);
            setMessage('moved');
            void queries.invalidateQueries({ queryKey: cashKey(branchId) });
          }}
        />
      )}
    </>
  );
}
