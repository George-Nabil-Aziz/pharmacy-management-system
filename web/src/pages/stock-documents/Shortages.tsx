import { useTranslation } from 'react-i18next';
import { hasCode } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import type { Shortage } from './documents';

/** Which batches have less than the document takes (US-04-11-AC4, US-04-12-AC4). */
export function Shortages({ error, nameOf }: { error: unknown; nameOf: (batchId: string) => string }) {
  const { t } = useTranslation('stockDocuments');
  const format = useFormatSettings();
  if (!hasCode(error, 'INVENTORY.INSUFFICIENT_STOCK')) return null;
  return (
    <ul className="list-disc ps-6">
      {(error.extensions.shortages as Shortage[]).map((s) => (
        <li key={s.batchId}>
          <bdi>{nameOf(s.batchId)}</bdi>
          <span className="block text-sm">{t('shortage', { requested: formatNumber(s.requested, format), available: formatNumber(s.sellable, format) })}</span>
        </li>
      ))}
    </ul>
  );
}
