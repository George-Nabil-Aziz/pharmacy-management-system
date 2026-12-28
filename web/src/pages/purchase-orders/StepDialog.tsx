import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetchWithEtag } from '../../api/client';
import type { Versioned } from '../../lib/useRecord';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { REASON } from '../suppliers/suppliers';
import type { Order } from './orders';

interface Props {
  step: 'approve' | 'reject' | 'cancel' | 'close';
  order: Order;
  path: string;
  /** The version the user decides about. */
  etag: string | undefined;
  onDone: (order: Versioned<Order>) => void;
  onReload: () => unknown;
  onClose: () => void;
}

/** One decision about an order. Repeating it after a lost answer is harmless: each is possible in one state only. */
export function StepDialog({ step, order, path, etag, onDone, onReload, onClose }: Props) {
  const { t } = useTranslation('purchaseOrders');
  const [outdated, setOutdated] = useState(false);
  const send = async (reason?: string) => {
    try {
      onDone(await apiFetchWithEtag<Order>(`${path}/${step}`, { method: 'POST', body: { reason }, ifMatch: etag }));
    } catch (error) {
      setOutdated(error instanceof ApiError && (error.status === 412 || ['PROCUREMENT.PURCHASE_ORDER_INVALID_TRANSITION', 'PROCUREMENT.PURCHASE_ORDER_HAS_RECEIPTS'].includes(error.code)));
      throw error;
    }
  };
  const isComplete = step === 'close' && order.status === 'Received';
  const texts = `steps.${step}`;
  const help = (
    <>
      <p>{t(isComplete ? 'steps.close.helpComplete' : `${texts}.help`)}</p>
      {outdated && (
        <Button variant="secondary" onClick={() => void onReload()}>
          {t('common:reload')}
        </Button>
      )}
    </>
  );
  // Only what is refused, or what will not come any more, needs a reason.
  return step === 'approve' || isComplete ? (
    <ConfirmDialog title={t(`${texts}.open`)} confirmLabel={t(`${texts}.confirm`)} onConfirm={() => send()} onClose={onClose}>
      {help}
    </ConfirmDialog>
  ) : (
    <ReasonDialog title={t(`${texts}.open`)} submitLabel={t(`${texts}.confirm`)} rule={REASON} danger onSubmit={send} onClose={onClose}>
      {help}
    </ReasonDialog>
  );
}
