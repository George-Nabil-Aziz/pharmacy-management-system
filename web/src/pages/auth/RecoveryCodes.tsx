import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';

/** The only time the recovery codes are visible: the server keeps no readable copy. */
export function RecoveryCodes({ codes, onDone }: { codes: string[]; onDone: () => void }) {
  const { t } = useTranslation('auth');
  const [copied, setCopied] = useState<'copied' | 'copyFailed' | null>(null);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(codes.join('\n'));
      setCopied('copied');
    } catch {
      setCopied('copyFailed'); // browsers allow it only on a secure connection
    }
  };
  return (
    <div className="space-y-4">
      <Alert tone="warning">{t('mfa.recoveryHelp')}</Alert>
      <ul dir="ltr" aria-label={t('mfa.recoveryTitle')} className="grid grid-cols-2 gap-2 rounded-md border border-line bg-page p-4 text-center select-all">
        {codes.map((c) => (
          <li key={c}>
            <code>{c}</code>
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap gap-3">
        <Button variant="secondary" onClick={() => void copy()}>
          {t('mfa.copy')}
        </Button>
        <Button onClick={onDone}>{t('mfa.kept')}</Button>
      </div>
      <p role="status">{copied && t(`mfa.${copied}`)}</p>
    </div>
  );
}
