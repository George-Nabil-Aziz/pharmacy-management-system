import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { AuthCard } from './AuthCard';
import { email } from './rules';

const schema = z.object({ email });

export function ForgotPasswordPage() {
  const { t } = useTranslation('auth');
  const [sent, setSent] = useState(false);
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(schema, { email: '' }, async (body) => {
    await apiFetch('/auth/password/forgot', { method: 'POST', body });
    setSent(true);
  });
  return (
    <AuthCard title={t('forgot.title')}>
      <div className="space-y-4">
        {sent ? (
          <Alert>{t('forgot.sent')}</Alert>
        ) : (
          <form onSubmit={onSubmit} noValidate className="space-y-4">
            <p className="text-muted">{t('forgot.help')}</p>
            <ErrorAlert error={failure} />
            <TextField label={t('email')} type="email" dir="ltr" autoComplete="username" autoFocus error={errorOf('email')} {...register('email')} />
            <Button type="submit" busy={busy} className="w-full">
              {t('forgot.submit')}
            </Button>
          </form>
        )}
        <Link to="/login" className="block text-center text-accent underline">
          {t('backToLogin')}
        </Link>
      </div>
    </AuthCard>
  );
}
