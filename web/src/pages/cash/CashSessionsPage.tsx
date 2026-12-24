import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { useCan } from '../../auth/session';
import { PageHeader } from '../../ui/PageHeader';
import { OwnSession } from './OwnSession';
import { SessionHistory } from './SessionHistory';

/** The user's own cash session and, for a manager, every session of the branch (US-06-08…11). */
export function CashSessionsPage() {
  const { t } = useTranslation('cash');
  const { branchId } = useParams() as { branchId: string };
  const canManage = useCan('sales.cash-sessions.manage');
  return (
    <>
      <PageHeader title={t('title')} />
      <OwnSession key={branchId} branchId={branchId} />
      {canManage && <SessionHistory branchId={branchId} />}
    </>
  );
}
