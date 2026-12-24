import { useTranslation } from 'react-i18next';
import { Alert } from '../ui/Alert';
import { Button } from '../ui/Button';

/** Shown when a page cannot be drawn, for example because a newer version of the application replaced its files. */
export function RouteError() {
  const { t } = useTranslation();
  return (
    <div className="mx-auto max-w-md space-y-4 p-6">
      <Alert tone="danger">{t('pageFailed')}</Alert>
      <Button onClick={() => window.location.reload()}>{t('reload')}</Button>
    </div>
  );
}
