import { useTranslation } from 'react-i18next';
import { apiFetchWithEtag } from '../../api/client';
import { formatMoney, formatNumber } from '../../lib/format';
import { localName } from '../../lib/localName';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import type { Versioned } from '../../lib/useRecord';
import { Alert } from '../../ui/Alert';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { returnsPath, type SupplierReturn } from './supplierReturns';

interface Props {
  branchId: string;
  record: Versioned<SupplierReturn>;
  onPosted: (record: Versioned<SupplierReturn>) => void;
  onReload: () => unknown;
  onClose: () => void;
}

/** Confirms that the stock leaves the branch. Pressing the button again after a lost answer posts it only once. */
export function PostReturnDialog({ branchId, record: { data: r, etag }, onPosted, onReload, onClose }: Props) {
  const { t } = useTranslation('supplierReturns');
  const format = useFormatSettings();
  const keyFor = useIdempotencyKey();
  return (
    <ConfirmDialog
      title={t('post.title')}
      confirmLabel={t('post.confirm')}
      onClose={onClose}
      onReload={async () => {
        await onReload();
        onClose();
      }}
      onConfirm={async () => onPosted(await apiFetchWithEtag<SupplierReturn>(`${returnsPath(branchId)}/${r.id}/post`, { method: 'POST', ifMatch: etag ?? undefined, idempotencyKey: keyFor({ id: r.id, etag }) }))}
    >
      <p>{t('post.summary', { supplier: localName(r.supplier, format.language), batches: formatNumber(r.lines.length, format), total: formatMoney(r.totalValue, format) })}</p>
      <p className="text-muted">{t('post.help')}</p>
      {r.lines.some((l) => l.medicine.isControlled) && <Alert tone="warning">{t('controlledHelp')}</Alert>}
    </ConfirmDialog>
  );
}
