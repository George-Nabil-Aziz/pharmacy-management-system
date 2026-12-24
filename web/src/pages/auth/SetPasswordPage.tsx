import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { AuthCard } from './AuthCard';
import { setPasswordSchema } from './rules';

/** Reached from an e-mailed link: a forgotten password, or the first password of an invited user. */
export function SetPasswordPage({ kind }: { kind: 'reset' | 'invitation' }) {
  const { t } = useTranslation('auth');
  const [params, setParams] = useSearchParams();
  const [token] = useState(() => params.get('token') ?? '');
  const [done, setDone] = useState(false);
  // The token must not stay in the address bar or the history.
  useEffect(() => setParams({}, { replace: true }), [setParams]);

  const { register, onSubmit, errorOf, failure, busy } = useApiForm(setPasswordSchema, { newPassword: '', confirmPassword: '' }, async ({ newPassword }) => {
    if (kind === 'reset') await apiFetch('/auth/password/reset', { method: 'POST', body: { token, newPassword } });
    else await apiFetch('/auth/invitations/accept', { method: 'POST', body: { token, password: newPassword } });
    setDone(true);
  }, { password: 'newPassword' });

  return (
    <AuthCard title={t(`${kind}.title`)}>
      {done ? (
        <div className="space-y-4">
          <Alert>{t(`${kind}.done`)}</Alert>
          <Link to="/login" className="block text-center text-accent underline">
            {t('login.title')}
          </Link>
        </div>
      ) : (
        <form onSubmit={onSubmit} noValidate className="space-y-4">
          <ErrorAlert error={token ? failure : 'IDENTITY.TOKEN_INVALID_OR_EXPIRED'} />
          <TextField label={t('newPassword')} hint={t('passwordHint')} type="password" dir="ltr" autoComplete="new-password" error={errorOf('newPassword')} {...register('newPassword')} />
          <TextField label={t('confirmPassword')} type="password" dir="ltr" autoComplete="new-password" error={errorOf('confirmPassword')} {...register('confirmPassword')} />
          <Button type="submit" busy={busy} disabled={!token} className="w-full">
            {t('savePassword')}
          </Button>
        </form>
      )}
    </AuthCard>
  );
}
