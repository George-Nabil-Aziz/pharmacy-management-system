import { Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { useActiveBranch, useSession } from '../../auth/session';
import { lazyPage } from '../../lib/lazyPage';
import { PageHeader } from '../../ui/PageHeader';
import { Loading } from '../../ui/QueryView';
import { DASHBOARD_PERMISSIONS } from './tiles';

const Dashboard = lazyPage(() => import('./Dashboard'), 'Dashboard');

export function HomePage() {
  const { t } = useTranslation('navigation');
  const me = useSession((s) => s.me);
  const branch = useActiveBranch();
  return (
    <>
      <PageHeader title={t('welcome', { name: me?.fullName })} />
      {branch && DASHBOARD_PERMISSIONS.some((p) => me?.permissions.includes(p)) && (
        <Suspense fallback={<Loading />}>
          <Dashboard branchId={branch.id} />
        </Suspense>
      )}
    </>
  );
}
