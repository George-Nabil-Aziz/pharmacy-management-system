import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { Alert } from '../../ui/Alert';

/** Shown after a file was asked for that is made in the background. */
export function ExportStarted() {
  const { t } = useTranslation('exports');
  return (
    <Alert>
      {t('started')}{' '}
      <Link to="/exports" className="text-accent underline">
        {t('open')}
      </Link>
    </Alert>
  );
}
