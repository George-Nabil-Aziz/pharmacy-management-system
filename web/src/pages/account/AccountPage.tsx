import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { signOutEverywhere } from '../../auth/actions';
import { useSession } from '../../auth/session';
import { Button, ButtonLink } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { PageHeader } from '../../ui/PageHeader';
import { Sessions } from '../users/Sessions';
import { EmailNotifications } from './EmailNotifications';
import { TwoStep } from './TwoStep';

/** The signed-in user's own page: password, two-step sign-in and sessions (US-01-16, US-01-19). */
export function AccountPage() {
  const { t } = useTranslation('users');
  const { fullName, email } = useSession((s) => s.me!);
  const [signingOut, setSigningOut] = useState(false);
  return (
    <>
      <PageHeader
        title={t('account.title')}
        description={
          <>
            <bdi>{fullName}</bdi> <bdi dir="ltr">{email}</bdi>
          </>
        }
      >
        <ButtonLink to="/change-password" variant="secondary">
          {t('account.changePassword')}
        </ButtonLink>
      </PageHeader>
      <TwoStep />
      <EmailNotifications />
      <Sessions
        title={t('account.sessions')}
        path="/auth/sessions"
        canEnd
        actions={
          <Button variant="danger" onClick={() => setSigningOut(true)}>
            {t('account.signOutEverywhere')}
          </Button>
        }
      />
      {signingOut && (
        <ConfirmDialog
          title={t('account.signOutEverywhere')}
          confirmLabel={t('account.signOutEverywhere')}
          danger
          onClose={() => setSigningOut(false)}
          onConfirm={signOutEverywhere}
        >
          <p>{t('account.signOutHelp')}</p>
        </ConfirmDialog>
      )}
    </>
  );
}
