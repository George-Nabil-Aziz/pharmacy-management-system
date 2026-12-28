import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/client';
import { Button } from './Button';
import { useErrorText } from './useErrorText';

export function Alert({ tone = 'info', children }: { tone?: 'info' | 'warning' | 'danger'; children: ReactNode }) {
  const tones = { info: 'bg-accent-soft', warning: 'bg-warning-soft text-warning', danger: 'bg-danger-soft text-danger' };
  return (
    <div role={tone === 'danger' ? 'alert' : 'status'} className={`rounded-md px-4 py-3 ${tones[tone]}`}>
      {children}
    </div>
  );
}

/**
 * Shows a failed request; renders nothing when there is no error. When somebody else changed the record in the meantime
 * (412), or created it before this form knew of it (428), it offers to reload it.
 */
export function ErrorAlert({ error, onReload }: { error: unknown; onReload?: () => unknown }) {
  const errorText = useErrorText();
  const { t } = useTranslation();
  if (!error) return null;
  return (
    <Alert tone="danger">
      <p>{errorText(error)}</p>
      {onReload && error instanceof ApiError && (error.status === 412 || error.status === 428) && (
        <Button variant="secondary" className="mt-3 text-ink" onClick={() => void onReload()}>
          {t('reload')}
        </Button>
      )}
    </Alert>
  );
}
