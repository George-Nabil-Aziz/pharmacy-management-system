import { useTranslation } from 'react-i18next';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { NewTabLink } from './NewTabLink';

export interface DuplicateMatch {
  id: string;
  code: string;
  tradeNameEn: string;
}

/** Shows the medicines with the same name, form and strength, and lets the user add another one anyway (FR-03-012). */
export function DuplicateWarning({ matches, onConfirm }: { matches: DuplicateMatch[]; onConfirm: () => void }) {
  const { t } = useTranslation('catalog');
  return (
    <Alert tone="warning">
      <p>{t('duplicate.found')}</p>
      <ul className="my-3 list-inside list-disc">
        {matches.map((m) => (
          <li key={m.id}>
            <NewTabLink to={`/catalog/medicines/${m.id}`}>{`${m.tradeNameEn} (${m.code})`}</NewTabLink>
          </li>
        ))}
      </ul>
      <Button variant="secondary" className="text-ink" onClick={onConfirm}>
        {t('duplicate.confirm')}
      </Button>
    </Alert>
  );
}
