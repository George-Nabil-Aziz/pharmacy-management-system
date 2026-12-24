import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';

/** A link that keeps the form on this page: it opens in a new tab and says so. */
export function NewTabLink({ to, children }: { to: string; children: string }) {
  const { t } = useTranslation('catalog');
  return (
    <Link to={to} target="_blank" className="underline">
      <bdi>{children}</bdi> <span className="text-sm">{t('newTab')}</span>
    </Link>
  );
}
