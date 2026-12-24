import { useTranslation } from 'react-i18next';
import { useSession } from '../../auth/session';

export function HomePage() {
  const { t } = useTranslation('navigation');
  const name = useSession((s) => s.me?.fullName);
  return <h1 className="text-2xl font-semibold">{t('welcome', { name })}</h1>;
}
