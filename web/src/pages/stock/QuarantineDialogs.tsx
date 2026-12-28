import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch, apiFetchWithEtag } from '../../api/client';
import { formatDate, formatNumber } from '../../lib/format';
import { orNull } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { useIdempotencyKey } from '../../lib/useIdempotencyKey';
import { Alert } from '../../ui/Alert';
import { Button } from '../../ui/Button';
import { DataTable } from '../../ui/DataTable';
import { Dialog, DialogActions } from '../../ui/Dialog';
import { TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { ReasonDialog } from '../../ui/ReasonDialog';
import type { BatchDialogProps } from './BatchDialogs';
import { REASON, stockKey, type Batch, type Recall } from './stock';

type Props = Omit<BatchDialogProps, 'onReload'>;

const schema = z.object({
  reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code),
  recallReference: z.string().trim().max(100, 'COMMON.MAX_LENGTH'),
});

/** Blocks this batch from sale (US-04-17-AC1). */
export function QuarantineDialog({ path, batch: { data }, onSaved, onClose }: Props) {
  const { t } = useTranslation('stock');
  const { field, onSubmit, failure, busy } = useApiForm(schema, { reason: '', recallReference: '' }, async ({ reason, recallReference }) =>
    onSaved(await apiFetchWithEtag<Batch>(`${path}/quarantine`, { method: 'POST', body: { reason, recallReference: orNull(recallReference) } })),
  );
  return (
    <FormDialog title={t('quarantine.open')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} danger submitLabel={t('quarantine.confirm')}>
      <p>{t('quarantine.help')}</p>
      {data.reserved > 0 && <p className="text-muted">{t('quarantine.reserved')}</p>}
      <TextAreaField label={t('common:reason')} hint={t('detail.reasonHint')} maxLength={REASON.max} {...field('reason')} />
      <TextField label={t('quarantine.reference')} hint={t('quarantine.referenceHint')} maxLength={100} {...field('recallReference')} />
    </FormDialog>
  );
}

/** Makes the batch sellable again, unless it has expired meanwhile (US-04-17-AC2). */
export function ReleaseDialog({ path, onSaved, onClose }: Props) {
  const { t } = useTranslation('stock');
  return (
    <ReasonDialog
      title={t('quarantine.release')}
      rule={REASON}
      onClose={onClose}
      onSubmit={async (reason) => onSaved(await apiFetchWithEtag<Batch>(`${path}/release`, { method: 'POST', body: { reason } }))}
    >
      <p>{t('quarantine.releaseHelp')}</p>
    </ReasonDialog>
  );
}

/** Blocks this batch number in every branch, and shows where it is (US-04-17-AC4). */
export function RecallDialog({ branchId, batch, onClose, onRecalled }: { branchId: string; batch: Batch; onClose: () => void; onRecalled: () => unknown }) {
  const { t } = useTranslation('stock');
  const format = useFormatSettings();
  const queries = useQueryClient();
  const keyFor = useIdempotencyKey();
  const [recall, setRecall] = useState<Recall | null>(null);
  const { field, onSubmit, failure, busy } = useApiForm(schema, { reason: '', recallReference: '' }, async ({ reason, recallReference }) => {
    const body = { medicineId: batch.medicine.id, batchNumber: batch.batchNumber, reason, recallReference: orNull(recallReference) };
    setRecall(await apiFetch<Recall>('/inventory/recalls', { method: 'POST', body, idempotencyKey: keyFor(body) }));
    void queries.invalidateQueries({ queryKey: [...stockKey(branchId), 'batches'] });
  });
  const title = t('quarantine.recallOf', { number: batch.batchNumber });
  if (recall) {
    const close = () => {
      onRecalled();
      onClose();
    };
    return (
      <Dialog title={title} onClose={close} wide>
        <div className="space-y-4">
          <Alert>{t('quarantine.recalled')}</Alert>
          <DataTable
            caption={t('quarantine.recalledBatches')}
            rows={recall.batches.map((b) => ({ ...b, id: b.batchId }))}
            empty={t('batches.empty')}
            columns={[
              { header: t('quarantine.branch'), cell: (b) => <bdi>{b.branchName}</bdi> },
              { header: t('expiryDate'), cell: (b) => <bdi>{formatDate(b.expiryDate, format)}</bdi> },
              { header: t('onHand'), numeric: true, cell: (b) => formatNumber(b.onHand, format) },
              { header: t('reserved'), numeric: true, cell: (b) => formatNumber(b.reserved, format) },
              { header: t('quarantine.before'), cell: (b) => (b.wasQuarantined ? t('quarantine.wasQuarantined') : t('quarantine.wasFree')) },
            ]}
          />
        </div>
        <DialogActions>
          <Button onClick={close}>{t('common:close')}</Button>
        </DialogActions>
      </Dialog>
    );
  }
  return (
    <FormDialog title={title} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} danger submitLabel={t('quarantine.recallConfirm')}>
      <p>{t('quarantine.recallHelp')}</p>
      <TextAreaField label={t('common:reason')} hint={t('detail.reasonHint')} maxLength={REASON.max} {...field('reason')} />
      <TextField label={t('quarantine.reference')} hint={t('quarantine.referenceHint')} maxLength={100} {...field('recallReference')} />
    </FormDialog>
  );
}
