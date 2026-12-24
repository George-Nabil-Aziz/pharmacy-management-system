import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';

/** The only time a temporary password is visible: the server keeps no readable copy, and neither do we. */
export function TemporaryPassword({ password, onDone }: { password: string; onDone: () => void }) {
  const { t } = useTranslation('users');
  const [copied, setCopied] = useState<'copied' | 'copyFailed' | null>(null);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(password);
      setCopied('copied');
    } catch {
      setCopied('copyFailed'); // browsers allow it only on a secure connection
    }
  };
  return (
    <section aria-label={t('temporary.title')} className="mb-6 max-w-lg space-y-4 rounded-lg border border-line bg-surface p-6">
      <h2 className="text-lg font-semibold">{t('temporary.title')}</h2>
      <Alert tone="warning">{t('temporary.once')}</Alert>
      <p>
        <code dir="ltr" className="rounded-md border border-line bg-page px-3 py-2 text-xl select-all">
          {password}
        </code>
      </p>
      <div className="flex flex-wrap gap-3">
        <Button autoFocus onClick={() => void copy()}>
          {t('temporary.copy')}
        </Button>
        <Button variant="secondary" onClick={onDone}>
          {t('temporary.done')}
        </Button>
      </div>
      <p role="status">{copied && t(`temporary.${copied}`)}</p>
    </section>
  );
}
