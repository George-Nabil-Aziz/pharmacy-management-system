import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, apiFetch, hasCode } from '../../api/client';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { OverrideDialog, type RequiredOverride } from '../../ui/OverrideDialog';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { cashKey } from '../cash/cash';
import { prescriptionsKey } from '../prescriptions/prescriptions';
import { salesKey, salesPath, type Sale } from './sales';

const REASON = { min: 10, max: 250, code: 'SALES.REASON_REQUIRED' };
const WHY = ['NotCompleted', 'OtherBusinessDate', 'CashSessionClosed', 'HasReturns'];

/** Cancels a sale of today completely. Without the permission a manager approves it here (US-06-20). */
export function VoidDialog({ branchId, sale, onVoided, onClose }: { branchId: string; sale: Sale; onVoided: () => void; onClose: () => void }) {
  const { t } = useTranslation('sales');
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  const [approval, setApproval] = useState<{ reason: string; required: RequiredOverride } | null>(null);
  const [why, setWhy] = useState<string | null>(null);

  const send = async (reason: string, overrideId: string | null) => {
    const body = { reason, overrideId };
    setWhy(null);
    try {
      await apiFetch<Sale>(`${salesPath(branchId)}/${sale.id}/void`, { method: 'POST', body, idempotencyKey: keyFor(body) });
    } catch (error) {
      const required = error instanceof ApiError ? (error.extensions.requiredOverride as RequiredOverride | undefined) : undefined;
      if (hasCode(error, 'IDENTITY.PERMISSION_DENIED') && required) return setApproval({ reason, required });
      if (hasCode(error, 'SALES.SALE_NOT_VOIDABLE')) setWhy(WHY.find((w) => w === error.extensions.reason) ?? null);
      throw error;
    }
    await Promise.all([salesKey(branchId), cashKey(branchId), prescriptionsKey(branchId)].map((queryKey) => queries.invalidateQueries({ queryKey })));
    onVoided();
  };
  const explained = why && <p>{t(`void.why.${why}`)}</p>;
  return approval ? (
    <OverrideDialog branchId={branchId} title={t('void.approval')} required={approval.required} onClose={onClose} onApproved={(granted) => send(approval.reason, granted.overrideId)}>
      {explained}
      <p>{t('void.approvalHelp', { number: sale.invoiceNumber })}</p>
    </OverrideDialog>
  ) : (
    <ReasonDialog title={t('void.title')} rule={REASON} danger onSubmit={(reason) => send(reason, null)} onClose={onClose}>
      {explained}
      <p>{t('void.help')}</p>
      {sale.payments.some((p) => p.method === 'Card') && <p className="font-semibold">{t('void.card')}</p>}
    </ReasonDialog>
  );
}
