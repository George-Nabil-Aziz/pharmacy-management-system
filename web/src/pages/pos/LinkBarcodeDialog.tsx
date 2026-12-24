import type { ReactNode } from 'react';
import { Controller } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetch } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { Combobox } from '../../ui/Combobox';
import { SelectField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { BarcodeConflict } from '../catalog/BarcodeConflict';
import { useMedicineChoices } from '../catalog/useMedicineChoices';

const schema = z.object({
  medicine: z
    .object({ id: z.string(), label: z.string() })
    .nullable()
    .refine((v): boolean => v !== null, 'COMMON.REQUIRED'),
  format: z.enum(['Gtin', 'Internal']),
});

/** Gives an unknown barcode to a medicine (US-06-02-AC3), after which it is sold like any scanned one. */
export function LinkBarcodeDialog({ code, notice, onLinked, onClose }: { code: string; notice: ReactNode; onLinked: () => void; onClose: () => void }) {
  const { t } = useTranslation(['pos', 'catalog']);
  const choices = useMedicineChoices();
  const { field, form, errorOf, onSubmit, failure, busy } = useApiForm(schema, { medicine: null, format: /^\d{8}$|^\d{12,14}$/.test(code) ? 'Gtin' : 'Internal' }, async (v) => {
    await apiFetch(`/catalog/medicines/${v.medicine!.id}/barcodes`, { method: 'POST', body: { code, format: v.format } });
    onLinked();
    onClose();
  });
  return (
    <FormDialog title={t('linkBarcode')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} submitLabel={t('link')}>
      {notice}
      <BarcodeConflict error={failure} />
      <p>
        {t('barcode')} <bdi dir="ltr">{code}</bdi>
      </p>
      <Controller control={form.control} name="medicine" render={({ field: f }) => <Combobox ref={f.ref} label={t('medicine')} error={errorOf('medicine')} value={f.value} onChange={f.onChange} {...choices} />} />
      <SelectField label={t('catalog:barcodeFormat')} {...field('format')}>
        <option value="Gtin">{t('catalog:formats.Gtin')}</option>
        <option value="Internal">{t('catalog:formats.Internal')}</option>
      </SelectField>
    </FormDialog>
  );
}
