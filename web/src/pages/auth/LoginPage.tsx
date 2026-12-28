import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { z } from 'zod';
import { ApiError } from '../../api/client';
import { signIn, signInWithCode } from '../../auth/actions';
import { useApiForm } from '../../lib/useApiForm';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { AuthCard } from './AuthCard';
import { anyCode, authenticatorCode } from './mfa';

const schema = z.object({ email: z.string().trim().min(1, 'COMMON.REQUIRED'), password: z.string().min(1, 'COMMON.REQUIRED') });

/** After signing in the router guard moves on to the page the user asked for. */
export function LoginPage() {
  const { t } = useTranslation('auth');
  const [mfaToken, setMfaToken] = useState<string | null>(null);
  const [startAgain, setStartAgain] = useState(false);
  return (
    <AuthCard title={mfaToken ? t('mfa.signInTitle') : t('login.title')}>
      {mfaToken ? (
        <CodeForm
          mfaToken={mfaToken}
          onOver={(failed) => {
            setStartAgain(failed);
            setMfaToken(null);
          }}
        />
      ) : (
        <PasswordForm
          startAgain={startAgain}
          onCodeNeeded={(token) => {
            setStartAgain(false);
            setMfaToken(token);
          }}
        />
      )}
    </AuthCard>
  );
}

function PasswordForm({ startAgain, onCodeNeeded }: { startAgain: boolean; onCodeNeeded: (mfaToken: string) => void }) {
  const { t } = useTranslation('auth');
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(schema, { email: '', password: '' }, async (v) => {
    const mfaToken = await signIn(v.email, v.password);
    if (mfaToken) onCodeNeeded(mfaToken);
  });
  return (
    <form onSubmit={onSubmit} noValidate className="space-y-4">
      {startAgain && !failure && <Alert tone="danger">{t('mfa.startAgain')}</Alert>}
      <ErrorAlert error={failure} />
      <TextField label={t('email')} type="email" dir="ltr" autoComplete="username" autoFocus error={errorOf('email')} {...register('email')} />
      <TextField label={t('password')} type="password" dir="ltr" autoComplete="current-password" error={errorOf('password')} {...register('password')} />
      <Button type="submit" busy={busy} className="w-full">
        {t('login.submit')}
      </Button>
      <Link to="/forgot-password" className="block text-center text-accent underline">
        {t('login.forgot')}
      </Link>
    </form>
  );
}

/** The second step (US-01-18). `onOver` goes back to the password; true when the server does not take a code any more. */
function CodeForm({ mfaToken, onOver }: { mfaToken: string; onOver: (failed: boolean) => void }) {
  const { t } = useTranslation('auth');
  const [recovery, setRecovery] = useState(false);
  const { field, onSubmit, failure, busy, form } = useApiForm(z.object({ code: recovery ? anyCode : authenticatorCode }), { code: '' }, async ({ code }) => {
    try {
      await signInWithCode(mfaToken, code);
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 401)) throw error;
      onOver(true);
    }
  });
  useEffect(() => {
    if (failure) form.resetField('code'); // it is not accepted a second time either
  }, [failure, form]);
  return (
    <form onSubmit={onSubmit} noValidate className="space-y-4">
      <p>{t(recovery ? 'mfa.enterRecovery' : 'mfa.enterCode')}</p>
      <ErrorAlert error={failure} />
      <TextField
        key={String(recovery)}
        label={t(recovery ? 'mfa.recoveryCode' : 'mfa.code')}
        inputMode={recovery ? 'text' : 'numeric'}
        dir="ltr"
        autoComplete={recovery ? 'off' : 'one-time-code'}
        autoFocus
        {...field('code')}
      />
      <Button type="submit" busy={busy} className="w-full">
        {t('login.submit')}
      </Button>
      <Button
        variant="quiet"
        className="w-full"
        onClick={() => {
          form.reset();
          setRecovery(!recovery);
        }}
      >
        {t(recovery ? 'mfa.useAuthenticator' : 'mfa.useRecovery')}
      </Button>
      <Button variant="quiet" className="w-full" onClick={() => onOver(false)}>
        {t('backToLogin')}
      </Button>
    </form>
  );
}
