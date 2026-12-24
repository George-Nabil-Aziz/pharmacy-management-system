import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { apiFetchWithEtag, hasCode } from '../../api/client';
import { useApiForm } from '../../lib/useApiForm';
import { usePreferences } from '../../stores/preferences';
import { Alert } from '../../ui/Alert';
import { SelectField, TextAreaField } from '../../ui/Field';
import { FormDialog } from '../../ui/FormDialog';
import { ReasonDialog } from '../../ui/ReasonDialog';
import { CLASSES, type Medicine } from './catalog';
import { IngredientRows } from './IngredientRows';
import { ingredientBody, ingredientFields, ingredientValues, REASON, reason, SERVER_NAMES } from './medicineForm';
import type { MedicineEditing } from './MedicinePage';

type Props = MedicineEditing & { onClose: () => void };

export function CompositionDialog({ medicine: { data, etag }, onSaved, onReload, onClose }: Props) {
  const { t } = useTranslation('catalog');
  const { field, errorOf, onSubmit, failure, busy, form } = useApiForm(
    z.object(ingredientFields),
    ingredientValues(data.ingredients, usePreferences((s) => s.language)),
    async (values) => onSaved(await apiFetchWithEtag<Medicine>(`/catalog/medicines/${data.id}/ingredients`, { method: 'PUT', body: ingredientBody(values), ifMatch: etag ?? undefined })),
    SERVER_NAMES,
  );
  return (
    <FormDialog title={t('changeComposition')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload} wide>
      <IngredientRows control={form.control} field={field} errorOf={errorOf} />
    </FormDialog>
  );
}

export function ClassificationDialog({ medicine: { data, etag }, onSaved, onReload, onClose }: Props) {
  const { t } = useTranslation('catalog');
  const { field, onSubmit, failure, busy } = useApiForm(z.object({ prescriptionClass: z.enum(CLASSES), reason }), { prescriptionClass: data.prescriptionClass, reason: '' }, async (body) =>
    onSaved(await apiFetchWithEtag<Medicine>(`/catalog/medicines/${data.id}/classification`, { method: 'PUT', body, ifMatch: etag ?? undefined })),
  );
  return (
    <FormDialog title={t('changeClass')} onSubmit={onSubmit} failure={failure} busy={busy} onClose={onClose} onReload={onReload}>
      <SelectField label={t('class')} {...field('prescriptionClass')}>
        {CLASSES.map((c) => (
          <option key={c} value={c}>
            {t(`classes.${c}`)}
          </option>
        ))}
      </SelectField>
      <TextAreaField label={t('common:reason')} maxLength={REASON.max} {...field('reason')} />
    </FormDialog>
  );
}

export function DeactivateMedicineDialog({ medicine: { data }, onSaved, onClose }: Props) {
  const { t } = useTranslation('catalog');
  const [hasStock, setHasStock] = useState(false);
  const deactivate = async (text: string) => {
    try {
      onSaved(await apiFetchWithEtag<Medicine>(`/catalog/medicines/${data.id}/deactivate`, { method: 'POST', body: { reason: text, acknowledgeStock: hasStock } }));
    } catch (error) {
      if (!hasCode(error, 'CATALOG.MEDICINE_HAS_STOCK')) throw error;
      setHasStock(true); // the next attempt says that the user knows
    }
  };
  return (
    <ReasonDialog title={t('deactivate')} rule={REASON} onSubmit={deactivate} onClose={onClose} submitLabel={t(hasStock ? 'deactivateWithStock' : 'common:deactivate')} danger>
      {hasStock ? <Alert tone="warning">{t('hasStock')}</Alert> : <p>{t('deactivateHelp')}</p>}
    </ReasonDialog>
  );
}
