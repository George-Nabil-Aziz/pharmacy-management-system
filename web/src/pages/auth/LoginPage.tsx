import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { z } from 'zod';
import { signIn } from '../../auth/actions';
import { useApiForm } from '../../lib/useApiForm';
import { ErrorAlert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { TextField } from '../../ui/Field';
import { AuthCard } from './AuthCard';

const schema = z.object({ email: z.string().trim().min(1, 'COMMON.REQUIRED'), password: z.string().min(1, 'COMMON.REQUIRED') });

export function LoginPage() {
  const { t } = useTranslation('auth');
  // After signing in the router guard moves on to the page the user asked for.
  const { register, onSubmit, errorOf, failure, busy } = useApiForm(schema, { email: '', password: '' }, (v) => signIn(v.email, v.password));
  return (
    <AuthCard title={t('login.title')}>
      <form onSubmit={onSubmit} noValidate className="space-y-4">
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
    </AuthCard>
  );
}
