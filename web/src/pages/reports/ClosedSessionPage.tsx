import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { PageHeader } from '../../ui/PageHeader';
import { QueryView } from '../../ui/QueryView';
import type { CashReport } from '../cash/cash';
import { PrintReport } from '../cash/PrintReport';
import { ReportView } from '../cash/ReportView';
import { reportsKey, reportsPath } from './reports';

/** The report of one cash session for those who check the cash of others (US-09-07). */
export function ClosedSessionPage() {
  const { t } = useTranslation('cash');
  const { branchId, sessionId } = useParams() as { branchId: string; sessionId: string };
  const report = useQuery({ queryKey: [...reportsKey(branchId), 'cash-session', sessionId], queryFn: () => apiFetch<CashReport>(`${reportsPath(branchId)}/cash-sessions/${sessionId}`), staleTime: 0 });
  return (
    <QueryView query={report}>
      {(data) => (
        <>
          <div className="print:hidden">
            <PageHeader title={t('sessionOf', { name: data.session.userName })}>
              <PrintReport />
            </PageHeader>
          </div>
          <ReportView branchId={branchId} report={data} readAt={report.dataUpdatedAt} />
        </>
      )}
    </QueryView>
  );
}
