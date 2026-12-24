import { useTranslation } from 'react-i18next';
import { useSession } from '../../auth/session';
import { PageHeader } from '../../ui/PageHeader';

export function HomePage() {
  const { t } = useTranslation('navigation');
  const name = useSession((s) => s.me?.fullName);
  return <PageHeader title={t('welcome', { name })} />;
}
