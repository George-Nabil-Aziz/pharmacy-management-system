import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { loadMe, signOut } from '../../auth/actions';
import { loadPreferences } from '../../auth/preferences';
import { useSession } from '../../auth/session';
import { useApiForm } from '../../lib/useApiForm';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { QrCode } from '../../ui/QrCode';
import { AuthCard } from './AuthCard';
import { authenticatorCode, MFA_STATUS } from './mfa';
import { RecoveryCodes } from './RecoveryCodes';

interface Started {
  secret: string;
  otpauthUri: string;
}

/**
 * Turning two-step sign-in on (US-01-18): password, QR code, first code, recovery codes. Also where the pharmacy sends owners and
 * managers who still have to do it (US-01-19).
 */
export function TwoStepPage() {
  const { t } = useTranslation('auth');
  const navigate = useNavigate();
  const queries = useQueryClient();
  const required = useSession((s) => s.me?.restriction === 'MfaEnrollmentRequired');
  const [started, setStarted] = useState<Started | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);

  const finish = async () => {
    await loadMe(); // without the restriction
    void loadPreferences();
    void queries.invalidateQueries({ queryKey: MFA_STATUS });
    await navigate(required ? '/' : '/settings/account');
  };
  return (
    <AuthCard title={codes ? t('mfa.recoveryTitle') : t('mfa.title')}>
      {codes ? (
        <RecoveryCodes codes={codes} onDone={() => void finish()} />
      ) : (
        <div className="space-y-4">
          {required && <Alert tone="warning">{t('mfa.required')}</Alert>}
          {started ? <FirstCode {...started} onConfirmed={setCodes} /> : <Password onStarted={setStarted} />}
          <Button variant="quiet" className="w-full" onClick={() => (required ? void signOut() : void navigate('/settings/account'))}>
            {required ? t('signOut') : t('cancel')}
          </Button>
        </div>
      )}
    </AuthCard>
  );
}

function Password({ onStarted }: { onStarted: (started: Started) => void }) {
  const { t } = useTranslation('auth');
  const { field, onSubmit, failure, busy } = useApiForm(z.object({ currentPassword: z.string().min(1, 'COMMON.REQUIRED') }), { currentPassword: '' }, async (body) =>
    onStarted(await apiFetch<Started>('/auth/mfa/totp/enroll', { method: 'POST', body })),
  );
  return (
    <form onSubmit={onSubmit} noValidate className="space-y-4">
      <p>{t('mfa.help')}</p>
      <ErrorAlert error={failure} />
      <TextField label={t('currentPassword')} type="password" dir="ltr" autoComplete="current-password" autoFocus {...field('currentPassword')} />
      <Button type="submit" busy={busy} className="w-full">
        {t('mfa.next')}
      </Button>
    </form>
  );
}

function FirstCode({ secret, otpauthUri, onConfirmed }: Started & { onConfirmed: (codes: string[]) => void }) {
  const { t } = useTranslation('auth');
  const { field, onSubmit, failure, busy } = useApiForm(z.object({ code: authenticatorCode }), { code: '' }, async (body) =>
    onConfirmed((await apiFetch<{ codes: string[] }>('/auth/mfa/totp/confirm', { method: 'POST', body })).codes),
  );
  return (
    <form onSubmit={onSubmit} noValidate className="space-y-4">
      <p>{t('mfa.scan')}</p>
      <QrCode text={otpauthUri} label={t('mfa.qr')} />
      <details>
        <summary className="cursor-pointer text-accent">{t('mfa.cannotScan')}</summary>
        <p className="mt-2">{t('mfa.typeSecret')}</p>
        <p className="mt-2 text-center">
          <code dir="ltr" className="break-all select-all">
            {secret.replace(/(.{4})(?=.)/g, '$1 ')}
          </code>
        </p>
      </details>
      <ErrorAlert error={failure} />
      <TextField label={t('mfa.code')} hint={t('mfa.codeHint')} inputMode="numeric" dir="ltr" autoComplete="one-time-code" autoFocus {...field('code')} />
      <Button type="submit" busy={busy} className="w-full">
        {t('mfa.turnOn')}
      </Button>
    </form>
  );
}
