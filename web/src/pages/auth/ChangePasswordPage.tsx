import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { apiFetch } from '../../api/client';
import { loadMe, signOut } from '../../auth/actions';
import { useSession } from '../../auth/session';
import { useApiForm } from '../../lib/useApiForm';
import { Alert, ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { AuthCard } from './AuthCard';
import { changePasswordSchema } from './rules';

export function ChangePasswordPage() {
  const { t } = useTranslation('auth');
  const navigate = useNavigate();
  const required = useSession((s) => s.me?.mustChangePassword ?? false);
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(
    changePasswordSchema,
    { currentPassword: '', newPassword: '', confirmPassword: '' },
    async ({ currentPassword, newPassword }) => {
      await apiFetch('/auth/password/change', { method: 'POST', body: { currentPassword, newPassword } });
      await loadMe();
      await navigate('/');
    },
  );
  return (
    <AuthCard title={t('change.title')}>
      <form onSubmit={onSubmit} noValidate className="space-y-4">
        {required && <Alert tone="warning">{t('change.required')}</Alert>}
        <ErrorAlert error={failure} />
        <TextField label={t('currentPassword')} type="password" dir="ltr" autoComplete="current-password" autoFocus error={errorOf('currentPassword')} {...register('currentPassword')} />
        <TextField label={t('newPassword')} hint={t('passwordHint')} type="password" dir="ltr" autoComplete="new-password" error={errorOf('newPassword')} {...register('newPassword')} />
        <TextField label={t('confirmPassword')} type="password" dir="ltr" autoComplete="new-password" error={errorOf('confirmPassword')} {...register('confirmPassword')} />
        <Button type="submit" busy={busy} className="w-full">
          {t('savePassword')}
        </Button>
        <Button variant="quiet" className="w-full" onClick={() => (required ? void signOut() : void navigate('/'))}>
          {required ? t('signOut') : t('cancel')}
        </Button>
      </form>
    </AuthCard>
  );
}
