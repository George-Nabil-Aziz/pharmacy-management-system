import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetchWithEtag } from '../../api/client';
import { asText, decimalText, orNull, requiredText } from '../../lib/fields';
import { useApiForm } from '../../lib/useApiForm';
import type { Versioned } from '../../lib/useRecord';
import { TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { readExpiry, showExpiry } from '../receipts/receipts';
import { REASON, type Batch } from './stock';

export interface BatchDialogProps {
  /** Path of the batch in the API. */
  path: string;
  batch: Versioned<Batch>;
  onReload: () => unknown;
  onSaved: (batch: Versioned<Batch>) => void;
  onClose: () => void;
}

const metadataSchema = z.object({
  batchNumber: requiredText,
  expiry: z.string().refine((v) => readExpiry(v) !== null, 'INVENTORY.EXPIRY_DATE_INVALID'),
  reason: z.string().trim().min(REASON.min, REASON.code).max(REASON.max, REASON.code),
});

/** Corrects what was typed wrong when the batch came in (US-04-14-AC1). */
export function MetadataDialog({ path, batch: { data, etag }, onReload, onSaved, onClose }: BatchDialogProps) {
  const { t } = useTranslation('stock');
  const { field, onSubmit, failure, busy } = useApiForm(
    metadataSchema,
    { batchNumber: data.batchNumber, expiry: showExpiry(data.expiryDate), reason: '' },
    async (values) => onSaved(await apiFetchWithEtag<Batch>(`${path}/metadata`, { method: 'PATCH', body: { ...values, expiry: readExpiry(values.expiry) }, ifMatch: etag ?? undefined })),
    { expiryDate: 'expiry' },
  );
  return (
    <FormDialog title={t('detail.correct')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <p className="text-muted">{t('detail.correctHelp')}</p>
      {data.ineligibleReason === 'Expired' && <p className="text-muted">{t('detail.expiredHelp')}</p>}
      <TextField label={t('batch')} dir="ltr" maxLength={40} {...field('batchNumber')} />
      <TextField label={t('expiryDate')} hint={t('detail.expiryHint')} dir="ltr" {...field('expiry')} />
      <TextAreaField label={t('common:reason')} hint={t('detail.reasonHint')} maxLength={REASON.max} {...field('reason')} />
    </FormDialog>
  );
}

const priceSchema = z.object({ sellingPriceOverride: decimalText(4, 'INVENTORY.SELLING_PRICE_INVALID') });

/** Gives the batch its own price, or takes it away (US-04-14-AC3). */
export function BatchPriceDialog({ path, batch: { data, etag }, onReload, onSaved, onClose }: BatchDialogProps) {
  const { t } = useTranslation('stock');
  const { field, onSubmit, failure, busy } = useApiForm(priceSchema, { sellingPriceOverride: asText(data.sellingPriceOverride) }, async (values) =>
    onSaved(await apiFetchWithEtag<Batch>(`${path}/selling-price-override`, { method: 'PUT', body: { sellingPriceOverride: orNull(values.sellingPriceOverride) }, ifMatch: etag ?? undefined })),
  );
  return (
    <FormDialog title={t('detail.setPrice')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <p className="text-muted">{t('detail.priceHelp')}</p>
      <TextField label={t('detail.packPrice')} hint={t('detail.priceHint')} dir="ltr" inputMode="decimal" {...field('sellingPriceOverride')} />
    </FormDialog>
  );
}
