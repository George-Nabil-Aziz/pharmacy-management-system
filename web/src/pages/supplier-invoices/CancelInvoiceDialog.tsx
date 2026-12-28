import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { apiFetchWithEtag, hasCode } from '../../api/client';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import type { Versioned } from '../../lib/useRecord';
import { Button } from '../../ui/Button';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { REASON } from '../suppliers/suppliers';
import type { Invoice } from './invoices';

interface Props {
  invoice: Invoice;
  path: string;
  onCancelled: (record: Versioned<Invoice>) => void;
  onReload: () => unknown;
  onClose: () => void;
}

/** Cancels a draft, or a posted invoice that nobody has paid (US-05-15). */
export function CancelInvoiceDialog({ invoice, path, onCancelled, onReload, onClose }: Props) {
  const { t } = useTranslation('supplierInvoices');
  const keyFor = useIdempotencyKey();
  const [outdated, setOutdated] = useState(false);
  const isDraft = invoice.status === 'Draft';
  const cancel = async (reason: string) => {
    try {
      onCancelled(await apiFetchWithEtag<Invoice>(`${path}/cancel`, { method: 'POST', body: { reason }, idempotencyKey: keyFor({ id: invoice.id, reason }) }));
    } catch (error) {
      setOutdated(hasCode(error, 'PROCUREMENT.INVOICE_NOT_DRAFT') || hasCode(error, 'PROCUREMENT.INVOICE_HAS_ALLOCATIONS'));
      throw error;
    }
  };
  return (
    <ReasonDialog title={t(isDraft ? 'cancel.draft' : 'cancel.posted')} rule={REASON} danger onSubmit={cancel} onClose={onClose}>
      <p>{t(isDraft ? 'cancel.draftHelp' : 'cancel.postedHelp')}</p>
      {outdated && (
        <Button variant="secondary" onClick={() => void onReload()}>
          {t('common:reload')}
        </Button>
      )}
    </ReasonDialog>
  );
}
