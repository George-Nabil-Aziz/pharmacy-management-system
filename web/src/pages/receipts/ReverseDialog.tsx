import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetchWithEtag, hasCode } from '../../api/client';
import { formatNumber } from '../../lib/format';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { useMedicineNames } from '../../lib/useMedicineNames';
import type { Versioned } from '../../lib/useRecord';
import { Button } from '../../ui/Button';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { REASON } from '../suppliers/suppliers';
import type { Receipt } from './receipts';

interface Shortage {
  lineId: string;
  required: number;
  available: number;
}

interface Props {
  receipt: Receipt;
  path: string;
  onReversed: (record: Versioned<Receipt>) => void;
  onReload: () => unknown;
  onClose: () => void;
}

/** Takes the whole receipt out of stock again, as long as all of it is still there (US-05-07). */
export function ReverseDialog({ receipt, path, onReversed, onReload, onClose }: Props) {
  const { t } = useTranslation('receipts');
  const format = useFormatSettings();
  const names = useMedicineNames();
  const keyFor = useIdempotencyKey();
  const [shortages, setShortages] = useState<Shortage[]>([]);
  const [outdated, setOutdated] = useState(false);
  const reverse = async (reason: string) => {
    setShortages([]);
    try {
      onReversed(await apiFetchWithEtag<Receipt>(`${path}/reverse`, { method: 'POST', body: { reason }, idempotencyKey: keyFor({ id: receipt.id, reason }) }));
    } catch (error) {
      if (hasCode(error, 'PROCUREMENT.RECEIPT_QUANTITY_CONSUMED')) setShortages(error.extensions.lines as Shortage[]);
      setOutdated(hasCode(error, 'PROCUREMENT.RECEIPT_NOT_POSTED'));
      throw error;
    }
  };
  return (
    <ReasonDialog title={t('reverse.open')} rule={REASON} danger onSubmit={reverse} onClose={onClose}>
      <p>{t('reverse.help')}</p>
      {shortages.length > 0 && (
        <ul className="list-disc ps-6">
          {shortages.map((s) => {
            const line = receipt.lines.find((l) => l.id === s.lineId);
            return (
              <li key={s.lineId}>
                <bdi>{line && names(line.medicine).primary}</bdi> <bdi dir="ltr">{line?.batchNumber}</bdi>
                <span className="block text-sm">{t('reverse.shortage', { required: formatNumber(s.required, format), available: formatNumber(s.available, format) })}</span>
              </li>
            );
          })}
        </ul>
      )}
      {outdated && (
        <Button variant="secondary" onClick={() => void onReload()}>
          {t('common:reload')}
        </Button>
      )}
    </ReasonDialog>
  );
}
