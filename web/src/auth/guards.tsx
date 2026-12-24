import { useTranslation } from 'react-i18next';
import { Navigate, Outlet, useLocation } from 'react-router';
import { Alert } from '../ui/Alert';
import { useCan, useSession } from './session';

/** Sends signed-out users to the login page and remembers where they were going. */
export function SignedIn() {
  const { status, me } = useSession();
  const { pathname } = useLocation();
  if (status !== 'signedIn') return <Navigate to="/login" replace state={{ from: pathname }} />;
  if (me?.mustChangePassword && pathname !== '/change-password') return <Navigate to="/change-password" replace />;
  return <Outlet />;
}

export function SignedOut() {
  const status = useSession((s) => s.status);
  const from = (useLocation().state as { from?: string } | null)?.from;
  return status === 'signedIn' ? <Navigate to={from ?? '/'} replace /> : <Outlet />;
}

/** Explains a missing permission instead of opening a page that can only show errors. The server checks every request. */
export function Allowed({ permission }: { permission: string }) {
  const { t } = useTranslation('errors');
  return useCan(permission) ? <Outlet /> : <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { keySeparator: false })}</Alert>;
}
