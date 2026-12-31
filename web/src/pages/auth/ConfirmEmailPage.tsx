import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { AuthCard } from './AuthCard';

/** Reached from an e-mailed link, signed in or not. A program that only looks at links in e-mails presses no button (US-10-15). */
export function ConfirmEmailPage() {
  const { t } = useTranslation('auth');
  const [params, setParams] = useSearchParams();
  const [token] = useState(() => params.get('token') ?? '');
  const [state, setState] = useState<'idle' | 'busy' | 'done'>('idle');
  const [failure, setFailure] = useState<unknown>(token ? null : 'IDENTITY.TOKEN_INVALID_OR_EXPIRED');
  // The token must not stay in the address bar or the history.
  useEffect(() => setParams({}, { replace: true }), [setParams]);
  const confirm = async () => {
    setState('busy');
    setFailure(null);
    try {
      await apiFetch('/auth/email/confirm', { method: 'POST', body: { token } });
      setState('done');
    } catch (error) {
      setFailure(error);
      setState('idle');
    }
  };
  return (
    <AuthCard title={t('confirmEmail.title')}>
      <div className="space-y-4">
        {state === 'done' ? (
          <>
            <Alert>{t('confirmEmail.done')}</Alert>
            <Link to="/" className="block text-center text-accent underline">
              {t('confirmEmail.open')}
            </Link>
          </>
        ) : (
          <>
            <ErrorAlert error={failure} />
            <p>{t('confirmEmail.help')}</p>
            <Button busy={state === 'busy'} disabled={!token} className="w-full" onClick={() => void confirm()}>
              {t('confirmEmail.action')}
            </Button>
          </>
        )}
      </div>
    </AuthCard>
  );
}
