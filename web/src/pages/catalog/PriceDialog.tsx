import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetchWithEtag, hasCode } from '../../api/client';
import { asText, orNull } from '../../lib/fields';
import { formatMoney } from '../../lib/format';
import { useApiForm } from '../../lib/useApiForm';
import { useFormatSettings } from '../../lib/useFormatSettings';
import { Alert } from '../../ui/Alert';
import { TextAreaField, TextField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import type { Medicine, Price } from './catalog';
import { priceFields, REASON, reason } from './medicineForm';
import type { MedicineEditing } from './MedicinePage';

interface Props extends MedicineEditing {
  /** The branch that gets its own price; without it the price of the organization changes. */
  branch?: { id: string; name: string; own?: Price };
  onClose: () => void;
}

const schema = z.object({ ...priceFields, reason });

/** Changes a price with its reason. The server asks again before a large change (BR-03-009). */
export function PriceDialog({ medicine: { data, etag }, branch, onSaved, onReload, onClose }: Props) {
  const { t } = useTranslation('catalog');
  const format = useFormatSettings();
  const current = branch?.own ?? data.price;
  /** The price the server wants confirmed; another price is checked again. */
  const [large, setLarge] = useState<string | null>(null);

  const { field, onSubmit, failure, busy } = useApiForm(schema, { packPrice: asText(current.packPrice), baseUnitPrice: asText(current.baseUnitPrice), reason: '' }, async (values) => {
    const path = branch ? `/branches/${branch.id}/catalog/medicines/${data.id}/price` : `/catalog/medicines/${data.id}/price`;
    const body = { ...values, baseUnitPrice: data.allowSplitPack ? orNull(values.baseUnitPrice) : null, confirmLargeChange: large === values.packPrice };
    try {
      onSaved(await apiFetchWithEtag<Medicine>(path, { method: 'PUT', body, ifMatch: etag ?? undefined }));
    } catch (error) {
      if (!hasCode(error, 'CATALOG.PRICE_CHANGE_CONFIRMATION_REQUIRED')) throw error;
      setLarge(values.packPrice);
    }
  });
  const packPrice = field('packPrice');

  return (
    <FormDialog
      title={branch ? t('setBranchPriceOf', { name: branch.name }) : t('changePrice')}
      onSubmit={onSubmit}
      failure={failure}
      busy={busy}
      onClose={onClose}
      onReload={onReload}
      submitLabel={large === null ? undefined : t('confirmLargeChange')}
    >
      {large !== null && (
        <Alert tone="warning">
          <p>{t('largeChange', { from: formatMoney(current.packPrice, format, 4), to: formatMoney(Number(large), format, 4) })}</p>
        </Alert>
      )}
      <TextField
        label={t('packPriceInput')}
        dir="ltr"
        inputMode="decimal"
        {...packPrice}
        onChange={(e) => {
          setLarge(null);
          return packPrice.onChange(e);
        }}
      />
      {data.allowSplitPack && <TextField label={t('unitPriceInput')} hint={t('unitPriceHint')} dir="ltr" inputMode="decimal" {...field('baseUnitPrice')} />}
      <TextAreaField label={t('common:reason')} maxLength={REASON.max} {...field('reason')} />
      {!branch && data.branchPrices.length > 0 && <p className="text-sm text-muted">{t('branchesKeepPrice')}</p>}
    </FormDialog>
  );
}
