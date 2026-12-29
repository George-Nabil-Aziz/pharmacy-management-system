import { useTranslation } from 'react-i18next';
import { Navigate, Outlet, useLocation } from 'react-router';
import { Alert } from '../ui/Alert';
import { useCan, useSession, type Permission } from './session';

interface Origin {
  from: string;
  /** Who was there; null when nobody was signed in yet. */
  userId: string | null;
}

/** Sends signed-out users to the login page and remembers where they were going. */
export function SignedIn() {
  const { status, me, lastUserId } = useSession();
  const { pathname } = useLocation();
  if (status !== 'signedIn') return <Navigate to="/login" replace state={{ from: pathname, userId: lastUserId } satisfies Origin} />;
  if (me?.mustChangePassword && pathname !== '/change-password') return <Navigate to="/change-password" replace />;
  if (me?.restriction === 'MfaEnrollmentRequired' && pathname !== '/two-step') return <Navigate to="/two-step" replace />;
  return <Outlet />;
}

/** After signing in: back to the page, but not to one that another user left open, for example the record of a patient. */
export function SignedOut() {
  const { status, me } = useSession();
  const origin = useLocation().state as Origin | null;
  if (status !== 'signedIn') return <Outlet />;
  return <Navigate to={origin && (!origin.userId || origin.userId === me?.userId) ? origin.from : '/'} replace />;
}

/** Explains a missing permission instead of opening a page that can only show errors. The server checks every request. */
export function Allowed({ permission }: { permission: Permission }) {
  const { t } = useTranslation('errors');
  return useCan(permission) ? <Outlet /> : <Alert tone="warning">{t('IDENTITY.PERMISSION_DENIED', { keySeparator: false })}</Alert>;
}
